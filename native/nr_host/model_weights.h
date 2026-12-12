#pragma once

// NRWD v1 interchange format from OptiScaler-F5. Only the named Preset B data
// resource is eligible. Keep the loaded DLL and its path, never write the file.
namespace model_weights {
struct Header {
    uint32_t magic, version;
    uint64_t size;
    uint32_t stock_crc, result_crc;
    uint64_t payload;
};
static_assert(sizeof(Header) == 32);

unsigned char *resource = nullptr;
std::vector<unsigned char> original;

uint32_t Crc32(const unsigned char *bytes, size_t count)
{
    uint32_t table[256];
    for (unsigned i = 0; i < 256; ++i) {
        unsigned v = i;
        for (int n = 0; n < 8; ++n)
            v = (v >> 1) ^ ((v & 1) ? 0xEDB88320u : 0);
        table[i] = v;
    }
    uint32_t crc = ~0u;
    for (size_t i = 0; i < count; ++i)
        crc = (crc >> 8) ^ table[(crc ^ bytes[i]) & 255];
    return ~crc;
}

bool Fail(const char *reason)
{
    Log("Preset B weights: %s", reason);
    return false;
}

// The singleton host owns this read-only resource from init through release.
// Only private, non-executable image data is writable during the copy.
bool CopyData(unsigned char *target, const std::vector<unsigned char> &data)
{
    MEMORY_BASIC_INFORMATION info{};
    if (!VirtualQuery(target, &info, sizeof(info)) || info.AllocationBase != g_runtime ||
        info.Type != MEM_IMAGE || info.Protect != PAGE_READONLY ||
        data.size() > info.RegionSize - (target - static_cast<unsigned char *>(info.BaseAddress)))
        return Fail("expected a contiguous read-only B resource");
    DWORD previous, ignored;
    if (!VirtualProtect(target, data.size(), PAGE_WRITECOPY, &previous))
        return Fail("cannot make a private copy of B data");
    memcpy(target, data.data(), data.size());
    if (!VirtualProtect(target, data.size(), previous, &ignored))
        return Fail("cannot restore resource protection");
    return true;
}

void Restore()
{
    if (resource && !CopyData(resource, original)) Log("B data restore failed");
    resource = nullptr;
    std::vector<unsigned char>().swap(original);
}

bool Apply(const wchar_t *path) try
{
    if (resource) return Fail("a weight set is already active");
    auto id = FindResourceW(g_runtime, L"WEIGHTS_CC_SMALL_FP8", MAKEINTRESOURCEW(10));
    if (!id) return Fail("this runtime has no B model");
    const DWORD size = SizeofResource(g_runtime, id);
    auto *stock = static_cast<unsigned char *>(LockResource(LoadResource(g_runtime, id)));
    if (!stock || !size || size > 512u * 1024 * 1024) return Fail("invalid B resource");

    struct File {
        FILE *handle = nullptr;
        ~File() { if (handle) fclose(handle); }
    } file;
    if (_wfopen_s(&file.handle, path, L"rb") != 0) return Fail("cannot open .diff");
    Header header{};
    if (fread(&header, sizeof(header), 1, file.handle) != 1 ||
        header.magic != 0x4457524E || header.version != 1 || header.size != size ||
        !header.payload || header.payload > size + 1024 * 1024)
        return Fail("invalid NRWD v1 file or model size mismatch");
    if (Crc32(stock, size) != header.stock_crc)
        return Fail("base CRC mismatch, select the matching 310.9.16 runtime");
    std::vector<unsigned char> packed(header.payload), weights(size);
    if (fread(packed.data(), 1, packed.size(), file.handle) != packed.size() ||
        fgetc(file.handle) != EOF || ferror(file.handle)) return Fail("invalid payload length");
    DECOMPRESSOR_HANDLE decoder = nullptr;
    if (!CreateDecompressor(COMPRESS_ALGORITHM_LZMS, nullptr, &decoder))
        return Fail("LZMS unavailable");
    SIZE_T actual = 0;
    const BOOL ok = Decompress(decoder, packed.data(), packed.size(), weights.data(), size, &actual);
    CloseDecompressor(decoder);
    if (!ok || actual != size) return Fail("damaged LZMS payload");
    for (size_t i = 0; i < size; ++i) weights[i] += stock[i];
    if (Crc32(weights.data(), size) != header.result_crc) return Fail("result CRC mismatch");

    original.assign(stock, stock + size);
    if (!CopyData(stock, weights)) return false;
    resource = stock;
    Log("Preset B NRWD loaded, size=%u CRC32=%08X -> %08X", size, header.stock_crc, header.result_crc);
    return true;
}
catch (...) { return Fail("cannot allocate model buffers"); }
} // namespace model_weights
