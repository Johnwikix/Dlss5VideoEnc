#pragma once
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include "LmxxfNrApi.h"

using Microsoft::WRL::ComPtr;

class Engine {
    LmxxfNrApi api{};
    void* context = nullptr;
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> producer, consumer;
    ComPtr<ID3D12Resource> input, upload, readback;
    ComPtr<ID3D12Fence> fence;
    HANDLE event = nullptr;
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
    UINT64 sequence = 0;
    int w, h;

    static void check(HRESULT hr) {
        if (FAILED(hr)) throw std::runtime_error("D3D12 error " + std::to_string(hr));
    }
    void nr(int status) {
        if (status == LMXXF_NR_OK) return;
        char message[1024]{};
        if (api.GetLastError) api.GetLastError(message, sizeof message);
        throw std::runtime_error("LmxxfNrRuntime " + std::to_string(status) + ": " + message);
    }
    static void transition(ID3D12GraphicsCommandList* list, ID3D12Resource* texture,
                           D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition = { texture, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, from, to };
        list->ResourceBarrier(1, &b);
    }
    void copy(ID3D12GraphicsCommandList* list, ID3D12Resource* texture, bool toGpu) {
        D3D12_TEXTURE_COPY_LOCATION gpu{}, buffer{};
        gpu.pResource = texture;
        gpu.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        buffer.pResource = toGpu ? upload.Get() : readback.Get();
        buffer.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        buffer.PlacedFootprint = footprint;
        const D3D12_BOX region{ 0, 0, 0, UINT(w), UINT(h), 1 };
        list->CopyTextureRegion(toGpu ? &gpu : &buffer, 0, 0, 0, toGpu ? &buffer : &gpu, &region);
    }
    void rows(unsigned char* pixels, bool toGpu) {
        auto buffer = toGpu ? upload.Get() : readback.Get();
        void* data = nullptr;
        D3D12_RANGE empty{};
        check(buffer->Map(0, toGpu ? &empty : nullptr, &data));
        for (int y = 0; y < h; y++) {
            auto row = static_cast<unsigned char*>(data) + size_t(y) * footprint.Footprint.RowPitch;
            auto rgba = pixels + size_t(y) * w * 4;
            memcpy(toGpu ? row : rgba, toGpu ? rgba : row, size_t(w) * 4);
        }
        buffer->Unmap(0, toGpu ? nullptr : &empty);
    }
    void submit(ID3D12GraphicsCommandList* list) {
        check(list->Close());
        ID3D12CommandList* command = list;
        queue->ExecuteCommandLists(1, &command);
    }
public:
    static constexpr const char* name = "Amd";

    Engine(int width, int height) : w(width), h(height) {
        ComPtr<IDXGIFactory1> factory;
        check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        for (UINT i = 0; ; i++) {
            ComPtr<IDXGIAdapter1> adapter;
            HRESULT hr = factory->EnumAdapters1(i, &adapter);
            if (hr == DXGI_ERROR_NOT_FOUND) break;
            check(hr);
            DXGI_ADAPTER_DESC1 desc{};
            check(adapter->GetDesc1(&desc));
            if (desc.VendorId != 0x1002 ||
                (!wcsstr(desc.Description, L"9060") && !wcsstr(desc.Description, L"9070"))) continue;
            check(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_12_0, IID_PPV_ARGS(&device)));
            break;
        }
        if (!device) throw std::runtime_error("AMD RDNA4 RX 9060 / 9070 device not found");
        D3D12_COMMAND_QUEUE_DESC q{};
        check(device->CreateCommandQueue(&q, IID_PPV_ARGS(&queue)));
        check(device->CreateCommandAllocator(q.Type, IID_PPV_ARGS(&allocator)));
        check(device->CreateCommandList(0, q.Type, allocator.Get(), nullptr, IID_PPV_ARGS(&producer)));
        check(producer->Close());
        check(device->CreateCommandList(0, q.Type, allocator.Get(), nullptr, IID_PPV_ARGS(&consumer)));
        check(consumer->Close());
        check(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
        event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!event) throw std::runtime_error("CreateEvent failed");

        D3D12_RESOURCE_DESC desc{};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = w; desc.Height = h;
        desc.DepthOrArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        heap.CreationNodeMask = heap.VisibleNodeMask = 1;
        check(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&input)));
        UINT64 size;
        device->GetCopyableFootprints(&desc, 0, 1, 0, &footprint, nullptr, nullptr, &size);
        desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        desc.Width = size; desc.Height = 1;
        desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        desc.Format = DXGI_FORMAT_UNKNOWN;
        heap.Type = D3D12_HEAP_TYPE_UPLOAD;
        check(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
            D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, IID_PPV_ARGS(&upload)));
        heap.Type = D3D12_HEAP_TYPE_READBACK;
        check(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readback)));

        HMODULE dll = LoadLibraryW(L".\\LmxxfNrRuntime.dll");
        if (!dll) throw std::runtime_error("Cannot load LmxxfNrRuntime.dll and HIP dependencies");
        auto get = reinterpret_cast<decltype(&LmxxfNrGetApi)>(GetProcAddress(dll, "LmxxfNrGetApi"));
        if (!get) throw std::runtime_error("Missing LmxxfNrGetApi");
        api.struct_size = LMXXF_NR_API_V1_SIZE;
        nr(get(LMXXF_NR_ABI_VERSION, &api));
        if (api.abi_version != LMXXF_NR_ABI_VERSION) throw std::runtime_error("Requires lmxxf ABI v1");
        const auto assets = asset(L"native-game-tiled-assets");
        LmxxfNrCreateInfo info{ sizeof(info), device.Get(), queue.Get(), assets.c_str(), 0 };
        nr(api.Create(&info, &context));
        nr(api.PrepareSession(context));
    }

    void frame(unsigned char* pixels) {
        check(allocator->Reset());
        check(producer->Reset(allocator.Get(), nullptr));
        rows(pixels, true);
        copy(producer.Get(), input.Get(), true);
        constexpr auto readable = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        transition(producer.Get(), input.Get(), D3D12_RESOURCE_STATE_COPY_DEST, readable);
        LmxxfNrFrameInfo info{};
        info.struct_size = sizeof(info);
        info.session_id = 1;
        info.frame_id = info.list_generation = ++sequence;
        info.command_list = producer.Get();
        info.color_width = w; info.color_height = h;
        info.color = input.Get(); info.color_state = readable;
        info.pre_exposure = info.exposure_scale = info.model_scale = 1;
        LmxxfNrJob job{ sizeof(job) };
        nr(api.PrepareFrame(context, &info, &job));
        auto out = static_cast<ID3D12Resource*>(job.private_output);
        if (!out || out->GetDesc().Format != DXGI_FORMAT_R8G8B8A8_UNORM ||
            out->GetDesc().Width < UINT(w) || out->GetDesc().Height < UINT(h))
            throw std::runtime_error("Unsupported lmxxf output texture");
        nr(api.RecordInputs(context, job.handle, producer.Get()));
        submit(producer.Get());
        nr(api.EnqueueHip(context, job.handle, queue.Get()));
        check(consumer->Reset(allocator.Get(), nullptr));
        nr(api.RecordOutputs(context, job.handle, consumer.Get()));
        transition(consumer.Get(), input.Get(), readable, D3D12_RESOURCE_STATE_COPY_DEST);
        transition(consumer.Get(), out, readable, D3D12_RESOURCE_STATE_COPY_SOURCE);
        copy(consumer.Get(), out, false);
        transition(consumer.Get(), out, D3D12_RESOURCE_STATE_COPY_SOURCE, readable);
        submit(consumer.Get());
        nr(api.Retire(context, job.handle));
        check(queue->Signal(fence.Get(), sequence));
        check(fence->SetEventOnCompletion(sequence, event));
        if (WaitForSingleObject(event, 90000) != WAIT_OBJECT_0) throw std::runtime_error("AMD frame timeout");
        check(device->GetDeviceRemovedReason());
        rows(pixels, false);
    }

    void finish() {
        nr(api.Drain(context));
        const int status = api.Destroy(context);
        context = nullptr;
        nr(status);
    }

    ~Engine() {
        if (context) { api.Drain(context); api.Destroy(context); }
        if (event) CloseHandle(event);
    }
};
