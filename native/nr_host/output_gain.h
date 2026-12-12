#pragma once

// Fixed descriptors for each in-flight slot. The stage runs after both NR
// features, before the slot is copied to a CUDA buffer or a readback heap.
namespace output_gain {
ID3D12RootSignature *root = nullptr;
ID3D12PipelineState *pipeline = nullptr;
ID3D12DescriptorHeap *heap = nullptr;
UINT stride = 0;

void Close()
{
    Release(pipeline);
    Release(root);
    Release(heap);
}

constexpr char shader[] = R"hlsl(
Texture2D<float4> original : register(t0);
Texture2D<float4> result : register(t1);
RWTexture2D<float4> destination : register(u0);
cbuffer Settings : register(b0) { uint2 origin; uint2 size; float gain; };
[numthreads(16,16,1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    if (any(tid.xy >= size)) return;
    uint2 p = origin + tid.xy;
    float4 a = original[p];
    float3 b = result[p].rgb;
    if (!all(isfinite(b))) b = a.rgb;
    float3 delta = b - a.rgb;
    // Limit only the extra extrapolation. Small edits stay proportional,
    // extreme edits cannot add another full-strength edge or shadow.
    float3 limit = 0.5 * max(abs(a.rgb), abs(b));
    float3 value = gain <= 1 ? a.rgb + gain * delta :
        b + clamp((gain - 1) * delta, -limit, limit);
    destination[p] = float4(saturate(value), a.a);
}
)hlsl";

bool Create()
{
    D3D12_DESCRIPTOR_RANGE ranges[] = {
        {D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 2, 0, 0, 0},
        {D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1, 0, 0, 2}
    };
    D3D12_ROOT_PARAMETER args[2] = {};
    args[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
    args[0].DescriptorTable = {2, ranges};
    args[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
    args[1].Constants = {0, 0, 5};
    D3D12_ROOT_SIGNATURE_DESC desc{2, args};
    ID3DBlob *blob = nullptr, *errors = nullptr;
    auto hr = D3D12SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION_1, &blob, &errors);
    Release(errors);
    if (SUCCEEDED(hr))
        hr = g_device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                                           IID_PPV_ARGS(&root));
    Release(blob);
    if (FAILED(hr)) return false;
    hr = D3DCompile(shader, sizeof(shader) - 1, nullptr, nullptr, nullptr, "main", "cs_5_0",
                    D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &blob, &errors);
    if (FAILED(hr) && errors) Log("Gain shader: %s", static_cast<char *>(errors->GetBufferPointer()));
    Release(errors);
    if (SUCCEEDED(hr)) {
        D3D12_COMPUTE_PIPELINE_STATE_DESC pso{};
        pso.pRootSignature = root;
        pso.CS = {blob->GetBufferPointer(), blob->GetBufferSize()};
        hr = g_device->CreateComputePipelineState(&pso, IID_PPV_ARGS(&pipeline));
    }
    Release(blob);
    if (FAILED(hr)) return false;
    D3D12_DESCRIPTOR_HEAP_DESC layout{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
        UINT(3 * g_slot_count), D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE, 0};
    if (FAILED(g_device->CreateDescriptorHeap(&layout, IID_PPV_ARGS(&heap)))) return false;
    stride = g_device->GetDescriptorHandleIncrementSize(layout.Type);
    auto cpu = heap->GetCPUDescriptorHandleForHeapStart();
    for (int i = 0; i < g_slot_count; ++i) {
        g_device->CreateShaderResourceView(g_slots[i].color, nullptr, cpu);
        cpu.ptr += stride;
        g_device->CreateShaderResourceView(g_slots[i].scratch, nullptr, cpu);
        cpu.ptr += stride;
        g_device->CreateUnorderedAccessView(g_slots[i].output, nullptr, nullptr, cpu);
        cpu.ptr += stride;
    }
    return true;
}

void Record(Slot &slot, UINT x, UINT y, UINT width, UINT height)
{
    auto *list = slot.list;
    D3D12_RESOURCE_BARRIER before[] = {
        Transition(slot.color, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE),
        Transition(slot.scratch, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE),
        Transition(slot.output, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_UNORDERED_ACCESS)
    };
    list->ResourceBarrier(3, before);
    list->SetPipelineState(pipeline);
    list->SetComputeRootSignature(root);
    list->SetDescriptorHeaps(1, &heap);
    auto gpu = heap->GetGPUDescriptorHandleForHeapStart();
    gpu.ptr += (size_t(&slot - g_slots) * 3) * stride;
    list->SetComputeRootDescriptorTable(0, gpu);
    const UINT rect[] = {x, y, width, height};
    list->SetComputeRoot32BitConstants(1, 4, rect, 0);
    list->SetComputeRoot32BitConstants(1, 1, &g_gain, 4);
    list->Dispatch((width + 15) / 16, (height + 15) / 16, 1);
    for (auto &b : before) std::swap(b.Transition.StateBefore, b.Transition.StateAfter);
    list->ResourceBarrier(3, before);
}
} // namespace output_gain
