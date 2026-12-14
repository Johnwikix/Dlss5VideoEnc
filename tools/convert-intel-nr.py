"""Convert two pinned public HT files into one Intel logical-v18 model.

Only the model and the independent hash manifest are read. No downloaded
code, PyTorch pickle, DLL, GPU or CUDA is needed. Keep results local.
Reference layouts: iamwavecut/MLX-DLSS and Uzbekunknown/dlss-nr-on-intel.
"""

import argparse
import hashlib
import json
from pathlib import Path
import numpy as np

HT = "4cc7a1ec1d9a3ea1dc3583a877dbebd9d434826cc2cf4f9903e9a7ec7f3ded07"
MANIFEST = "38924124fd9565fcd6cc02ea8cabf694cdd9be5d5fbde4aaa5a9a9d5301202b3"
RESULT = "7eedc9ab5442f1e82bf6971d493bffaf8ca74760b31c5c1fe0fd01dc2c24ef3f"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def header(path, expected):
    if digest(path) != expected:
        raise ValueError(f"Unexpected SHA256 for {path}, expected {expected}")
    with path.open("rb") as stream:
        n = int.from_bytes(stream.read(8), "little")
        return json.loads(stream.read(n)), 8 + n


def tensor(source, header, offset, i, key):
    entry = header[f"blocks.{i}.{key}"]
    start, end = entry["data_offsets"]
    dtype = {"F8_E4M3": "u1", "F16": "<f2", "F32": "<f4", "U8": "u1"}[entry["dtype"]]
    return np.frombuffer(
        source,
        offset=offset + start,
        count=(end - start) // np.dtype(dtype).itemsize,
        dtype=dtype,
    ).reshape(entry["shape"])


# FP8 E4M3FN to IEEE half. The checked input contains no NaN encodings.
index = np.arange(256)
exp = (index >> 3) & 15
mantissa = index & 7
magnitude = np.where(exp, (1 + mantissa / 8) * 2.0 ** (exp - 7), mantissa * 2.0 ** (-9))
vals = np.where(index & 128, -magnitude, magnitude).astype("<f2")

# Rebuild each packed record for comparison with the independent HT hashes.
# QMMA divides a 32x32 fragment among 32 lanes, four lanes per group.
idx = np.arange(1024)
rows = (idx // 16 % 4) * 4 + idx % 4 + idx % 8 // 4 * 16
cols = idx // 512 * 16 + (idx // 8 % 2) * 8 + idx // 64 % 8
perm = (rows & 17) + ((rows & 2) << 2) + ((rows & 12) >> 1)


def mat(x):
    k, n = x.shape
    tiles = x.reshape(k // 32, 32, n // 32, 32).transpose(0, 2, 1, 3)
    return tiles[:, :, perm, cols].tobytes()


def b(x):
    return x.tobytes()


pad = bytes(16)
ii = np.arange(256)
kr = ii // 8 % 4 * 2 + ii % 2 + ii % 4 // 2 * 8
nc = ii // 32 + ii % 8 // 4 * 8


def half(x):
    return x.reshape(16, -1, 16).transpose(1, 0, 2)[:, kr, nc].tobytes()


j = np.arange(64).reshape(8, 8).reshape(2, 4, 2, 4).transpose(0, 2, 1, 3).ravel()


def prior(x):
    y = x[:, j][:, :, j].reshape(-1, 4, 16, 4, 16).transpose(0, 1, 3, 2, 4)
    return y[
        :, :, :, ii // 32 + ii % 4 // 2 * 8, ii % 8 // 4 * 8 + ii // 8 % 4 * 2 + ii % 2
    ].tobytes()


def convert(model, reference):
    h, offset = header(model, HT)
    ref, _ = header(reference, MANIFEST)
    meta = json.loads(ref["__metadata__"]["open_dlss5_manifest"])
    expected = {v["name"]: v["sha256"] for v in meta["weights"]}
    source = np.memmap(model, dtype="u1", mode="r")
    out = {}

    def verify_name(name, buf):
        if hashlib.sha256(buf).hexdigest() != expected.pop(name):
            raise ValueError(f"HT record mismatch: {name}")

    def verify(l, buf):
        verify_name(f"block{i}.layer{l}.layer", buf)

    def add(l, k, x):
        name = f"block{i}.layer{l}." + k
        if x.dtype == np.uint8:
            if ((x & 127) == 127).any():
                raise ValueError(f"Invalid E4M3 value in {name}")
            x = vals[x]
        out[name] = x

    for i in range(71):

        def d(k):
            return tensor(source, h, offset, i, k)

        def w(k):
            return d(k + ".weight").T

        # Encoder/decoder bridge.
        if i == 39:
            add(0, "conv_weight", w("proj"))
            add(0, "inp_upsample_sin", d("skip_scale"))
            verify(0, mat(w("proj")) + b(d("skip_scale")))
            continue
        sc = d("attn.temperature")
        g = len(sc)
        c = g * 32
        q = w("attn.qkv")
        pr = w("attn.proj")
        asx = d("attn.skip_scale")
        fs = d("ffn.skip_scale")
        # Reorder head-interleaved QKV into three contiguous channel ranges.
        qorder = q.reshape(c, g, 3, 32).transpose(0, 2, 1, 3).reshape(c, -1)
        qbytes = mat(q)
        l = 2 if g >= 16 else 0
        u = (4 if g == 32 else 3) if l else 0
        add(l, "qkv_weight", qorder)
        add(l, "attn_scale", sc)
        add(u, "projection_weight", pr)
        add(u, "attn_cos_skip", asx)
        add(1 if l else 0, "ffn_cos_skip", fs)
        if g != 32:
            # Logical v18 keeps physical bias tiles for the narrow and split families.
            a = d("attn.prior")
            add(
                l,
                "attn_bias",
                (
                    np.frombuffer(prior(a), dtype="<f2").reshape(a.shape)
                    if g in (1, 16)
                    else a
                ),
            )
        # Global ViT blocks with an independent attention scalar.
        if g == 32:
            x = w("ffn.fc1")
            y = w("ffn.fc2")
            add(0, "weight", x)
            add(1, "weight", y)
            add(3, "attention_scalar", d("opaque.layer3").view("<f2"))
            verify(0, mat(x) + pad)
            verify(1, mat(y) + b(fs))
            verify(2, b(sc) + qbytes)
            verify(3, b(d("opaque.layer3")))
            verify(4, mat(pr) + b(asx))
            continue
        # Split branches own eight independent 64 -> 256 -> 64 MLPs.
        if g == 16:

            def stack(k):
                return np.stack([w(f"ffn.branches.{o}." + k) for o in range(8)])

            x = stack("in_proj").transpose(1, 0, 2).reshape(c, c)
            y = stack("fc1")
            z = stack("fc2")
            v = w("ffn.contract")
            add(0, "first_projection_weight", x)
            add(0, "group_expand_weight", y)
            add(0, "group_project_weight", z)
            add(1, "weight3", v)
            verify(0, mat(x) + b"".join(map(mat, y)) + b"".join(map(mat, z)))
            verify(1, mat(v) + b(fs))
            verify(2, qbytes + prior(a) + b(sc))
            verify(3, mat(pr) + b(asx))
            if i == 30:
                add(4, "weight", w("to_vit"))
                verify(4, mat(w("to_vit")) + pad)
            continue
        # Swin blocks use either dense weights or four-branch grouped FFNs.
        if g == 1:
            x = w("ffn.fc1")
            y = w("ffn.fc2")
            add(0, "weight1", x)
            add(0, "weight2", y)
            buf = mat(x) + mat(y)
        else:

            def stack(k):
                return np.stack([w(f"ffn.experts.{o}." + k) for o in range(g)])

            x = stack("fc1")
            y = stack("fc2")
            z = w("ffn.fc3")
            add(
                0,
                "ffn_expand_weight",
                x.reshape(g, g, 32, 4, 32).transpose(0, 3, 1, 2, 4),
            )
            add(0, "ffn_branch_projection_weight", y.reshape(g, 4, 32, 32))
            add(0, "ffn_output_projection_weight", z)
            buf = (
                b"".join(map(mat, x))
                + mat(y.reshape(g, 4, 32, 32).transpose(0, 2, 1, 3).reshape(c, 128))
                + mat(z)
            )
        up = i in (48, 56, 62, 66)
        if up:
            add(0, "weight0", w("up"))
            buf += mat(w("up"))
        if not up or c == 32:
            buf += pad
        if i == 0:
            add(0, "input_adapter_weight", w("input_adapter"))
            buf += half(w("input_adapter"))
        buf += b(fs)
        if up:
            add(0, "sin", d("up.skip_scale"))
            buf += (pad if c == 32 else b"") + b(d("up.skip_scale"))
        elif i == 70:
            sin = d("merge.up_scale")
            cos = d("merge.adapter_scale")
            add(0, "inp_merge_sin", sin)
            add(0, "inp_merge_cos", cos)
            buf += b(sin) + b(cos)
        else:
            buf += pad
        buf += qbytes + prior(a) + b(sc)
        buf += bytes((-len(buf)) % 16) + mat(pr) + b(asx)
        if i in (4, 8, 14, 22):
            add(0, "weight0", w("down"))
            buf += mat(w("down"))
            buf += bytes(
                next(
                    v["data_size"]
                    for v in meta["weights"]
                    if v["name"] == f"block{i}.layer0.layer"
                )
                - len(buf)
            )
        elif i == 70:
            gain = np.concatenate((w("head.rgb"), w("head.logit")), axis=1)
            add(0, "blend_scale", d("blend_scale"))
            buf += pad
            for key, v in zip(("out_gain", "out_conv_weight"), np.split(gain, 2)):
                add(0, key, v)
                buf += half(np.pad(v, ((0, 0), (0, 12))))
        else:
            buf += pad
        verify(0, buf)

    verify_name("block70.layer0.blend_scale", b(out["block70.layer0.blend_scale"]))
    if expected or len(out) != 649:
        raise ValueError("Incomplete HT network A")
    return out


def save(out, dest):
    header = {
        "__metadata__": {
            "fully_logical": "true",
            "format": "dlssnr-logical-v18",
            "matrix_contract": "K-by-N; output = input @ weight",
            "decoded_tensor_count": "649",
            "opaque_output_tensor_count": "0",
            "topology": "A",
        }
    }
    n = 0
    names = sorted(out, key=lambda k: (out[k].dtype.itemsize * -1, k))
    for k in names:
        x = out[k]
        header[k] = {
            "dtype": "F16" if x.dtype.itemsize == 2 else "F32",
            "shape": list(x.shape),
            "data_offsets": [n, n + x.nbytes],
        }
        n += x.nbytes
    if n != 291511674:
        raise ValueError("Unexpected logical tensor size")
    raw = json.dumps(header, separators=(",", ":")).encode()
    raw += b" " * (-len(raw) % 8)
    with dest.open("xb") as dst:
        dst.write(len(raw).to_bytes(8, "little"))
        dst.write(raw)
        for k in names:
            dst.write(out[k].tobytes())

    if digest(dest) != RESULT:
        raise ValueError("Unexpected logical model digest")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("model", type=Path)
    parser.add_argument("reference", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    out = convert(args.model, args.reference)
    args.destination.parent.mkdir(parents=True, exist_ok=True)
    save(out, args.destination)
    print(f"Verified HT 153/153 records, logical-v18 649 tensors, SHA256 {RESULT}")


if __name__ == "__main__":
    main()
