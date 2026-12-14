// One child owns one GPU session. Transport is strictly synchronous: F + RGBA8 -> D + RGBA8.
// Closing stdin also terminates a worker whose parent exited unexpectedly.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <io.h>
#include <stdexcept>
#include <vector>
#include <string>

static std::wstring asset(const wchar_t* relative) {
    const wchar_t* root = _wgetenv(L"DLSS5_NR_ASSET_DIR");
    return std::wstring(root && *root ? root : L".") + L"\\" + relative;
}

#ifdef NR_INTEL
#include "nr_image_c.h"

static void openModel(nr_safetensors& model, char* error, size_t capacity) {
    auto path = asset(L"mlxw/dlssnr-logical.safetensors");
    int length = WideCharToMultiByte(CP_UTF8, 0, path.c_str(), -1, nullptr, 0, nullptr, nullptr);
    std::vector<char> utf8(length);
    if (!length || !WideCharToMultiByte(CP_UTF8, 0, path.c_str(), -1, utf8.data(), length, nullptr, nullptr))
        throw std::runtime_error("Invalid Intel model path");
    if (nr_st_open(utf8.data(), &model, error, capacity)) throw std::runtime_error(error);
    nr_topology topology{};
    if (nr_topology_from_safetensors(&model, &topology, error, capacity))
        throw std::runtime_error(error);
    if (model.count != 649 || topology.preset != 'A')
        throw std::runtime_error("Expected Intel logical network A (649 tensors)");
}

class Engine {
    nr_rt rt{};
    nr_safetensors model{};
    nr_img_pipe pipe{};
    nr_live_settings settings{};
    int raw = -1, w, h;
    size_t bytes;
    bool first = true;
    char error[1024]{};
public:
    static constexpr const char* name = "Intel";

    Engine(int width, int height) : w(width), h(height), bytes(size_t(w) * h * 4) {
        if (nr_rt_init(&rt, ".", error, sizeof error)) throw std::runtime_error(error);
        const char* device = xmx_device();
        if (!device || !strstr(device, "Intel") ||
            (!strstr(device, "140V") && !strstr(device, "B570") && !strstr(device, "B580")))
            throw std::runtime_error("Intel Arc 140V / B570 / B580 XMX Vulkan device not selected");
        openModel(model, error, sizeof error);
        if (nr_img_pipe_init(&pipe, &rt, &model, error, sizeof error)) throw std::runtime_error(error);
        nr_live_settings_default(&settings);
        raw = xmx_buf_create_kind(bytes, XMX_BUF_DEVICE);
        if (raw < 0) throw std::runtime_error(xmx_error());
    }

    void frame(unsigned char* pixels) {
        int answer = -1;
        if (xmx_buf_upload(raw, pixels, 0, bytes)) throw std::runtime_error(xmx_error());
        if (nr_img_pipe_process(&pipe, raw, w, h, NR_VK_FORMAT_R8G8B8A8_UNORM, &settings,
                0, -1, first, 0, nullptr, &answer, error, sizeof error)) throw std::runtime_error(error);
        if (answer < 0 || xmx_buf_download(answer, pixels, 0, bytes)) throw std::runtime_error(xmx_error());
        first = false;
    }

    void finish() {} // Synchronous download already completed the GPU work.

    ~Engine() {
        if (raw >= 0) xmx_buf_destroy(raw);
        nr_img_pipe_free(&pipe);
        nr_st_close(&model);
    }
};
#else
#include "amd.h"
#endif

static void transfer(HANDLE stream, unsigned char* ptr, DWORD size, bool write) {
    while (size) {
        DWORD done = 0;
        BOOL ok = write ? WriteFile(stream, ptr, size, &done, nullptr)
                        : ReadFile(stream, ptr, size, &done, nullptr);
        if (!ok || !done) throw std::runtime_error("NR pipe disconnected");
        ptr += done;
        size -= done;
    }
}

int main(int argc, char** argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
#ifdef NR_INTEL
    if (argc == 2 && !strcmp(argv[1], "--check-model")) {
        nr_safetensors model{};
        char error[1024]{};
        try {
            openModel(model, error, sizeof error);
            nr_st_close(&model);
            return 0;
        } catch (const std::exception& e) {
            fprintf(stderr, "Intel NR: %s\n", e.what());
            return 1;
        }
    }
#endif
    if (argc != 5 || strcmp(argv[1], "--nr-worker-v1") || strcmp(argv[2], Engine::name)) return 2;
    int w = atoi(argv[3]), h = atoi(argv[4]);
    if (w < 1 || h < 1 || static_cast<long long>(w) * h > 3840 * 2160) return 2;
    HANDLE in = GetStdHandle(STD_INPUT_HANDLE), out = nullptr;
    // Third-party printf diagnostics must never enter the binary frame channel.
    if (!DuplicateHandle(GetCurrentProcess(), GetStdHandle(STD_OUTPUT_HANDLE), GetCurrentProcess(),
                         &out, 0, FALSE, DUPLICATE_SAME_ACCESS)) return 3;
    if (_dup2(_fileno(stderr), _fileno(stdout))) return 3;
    SetStdHandle(STD_OUTPUT_HANDLE, GetStdHandle(STD_ERROR_HANDLE));
    try {
        auto reply = [out](unsigned char value) { transfer(out, &value, 1, true); };
        {
            Engine engine(w, h);
            std::vector<unsigned char> pixels(size_t(w) * h * 4);
            reply(Engine::name[0]);
            for (;;) {
                unsigned char op;
                transfer(in, &op, 1, false);
                if (op == 'Q') break;
                if (op != 'F') throw std::runtime_error("unknown NR operation");
                transfer(in, pixels.data(), DWORD(pixels.size()), false);
                engine.frame(pixels.data());
                reply('D');
                transfer(out, pixels.data(), DWORD(pixels.size()), true);
            }
            engine.finish();
        }
        reply('Q');
        CloseHandle(out);
        return 0;
    } catch (const std::exception& e) {
        fprintf(stderr, "%s NR: %s\n", Engine::name, e.what());
        return 1;
    }
}
