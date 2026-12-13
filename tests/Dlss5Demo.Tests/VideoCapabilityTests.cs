using Dlss5Demo.Core;

internal static class VideoCapabilityTests
{
    internal static void Availability()
    {
        static void Require(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
        }

        var intel = new GpuAdapter { VendorId = 0x8086, Description = "Intel Arc" };
        var amd = new GpuAdapter { VendorId = 0x1002, Description = "AMD Radeon" };
        var gtx = new GpuAdapter { VendorId = 0x10de, Description = "NVIDIA GeForce GTX 1660" };
        var rtx = gtx with { Description = "NVIDIA GeForce RTX 5070 Ti" };
        Require(VideoCapabilities.IsRtx(rtx) && !VideoCapabilities.IsRtx(gtx) &&
            !VideoCapabilities.IsRtx(amd with { Description = rtx.Description }), "RTX identification");
        Require(VideoCapabilities.HasBackend([intel, rtx], HardwareBackend.Intel) &&
            VideoCapabilities.HasBackend([intel, rtx], HardwareBackend.Nvidia) &&
            !VideoCapabilities.HasBackend([intel, rtx], HardwareBackend.Amd), "Hybrid graphics");
        Require(VideoCapabilities.HasBackend([amd], HardwareBackend.Amd) &&
            !VideoCapabilities.HasBackend([amd], HardwareBackend.Nvidia) &&
            VideoCapabilities.HasBackend([], HardwareBackend.Software), "AMD and CPU fallback");

        var caps = new VideoCapabilities
        {
            Encoders = ["hevc_qsv", "hevc_amf", "h264_nvenc", "libx264", "libvpx-vp9", "gif"],
            TenBitEncoders = ["hevc_qsv", "libvpx-vp9"],
        };
        Require(caps.CanEncode(VideoCodec.H265, HardwareBackend.Intel, true) &&
            caps.CanEncode(VideoCodec.H265, HardwareBackend.Amd) &&
            !caps.CanEncode(VideoCodec.H265, HardwareBackend.Amd, true) &&
            caps.CanEncode(VideoCodec.H264, HardwareBackend.Nvidia) &&
            !caps.CanEncode(VideoCodec.Av1, HardwareBackend.Nvidia), "Encoder and bit depth");
        Require(!caps.CanEncode(VideoCodec.Vp9, HardwareBackend.Intel) &&
            !caps.CanEncode(VideoCodec.Gif, HardwareBackend.Nvidia) &&
            caps.CanEncode(VideoCodec.Vp9, HardwareBackend.Software) && !caps.CanInterpolate &&
            (caps with { RifeLite = true }).CanInterpolate, "Software codecs and interpolation");
        Require(DlssVideoPipeline.SdrEncoderFormat("hevc_amf") == "nv12" &&
            DlssVideoPipeline.SdrEncoderFormat("hevc_qsv") == "nv12", "AMF/QSV input");
    }
}
