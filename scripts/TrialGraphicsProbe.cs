using System;
using System.Runtime.InteropServices;

// Smoke test only. Uses a 64 x 64, windowed buffer on a hidden test HWND.
// No presentation, fullscreen change, software fallback or input handling.
public static class ForgeLinkTrialGraphics
{
    [StructLayout(LayoutKind.Sequential)]
    struct SwapChainDescription
    {
        public uint Width, Height, RefreshNumerator, RefreshDenominator, Format, Scanline, Scaling;
        public uint SampleCount, SampleQuality;
        public uint Usage, BufferCount;
        public IntPtr OutputWindow;
        public int Windowed;
        public uint SwapEffect, Flags;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDeviceAndSwapChain(
        IntPtr adapter, uint driverType, IntPtr software, uint flags, IntPtr levels, uint levelCount,
        uint sdkVersion, ref SwapChainDescription description, out IntPtr swapChain, out IntPtr device,
        out uint featureLevel, out IntPtr context);

    public static string Verify(IntPtr window)
    {
        if (window == IntPtr.Zero) throw new ArgumentException("Missing test window.");
        var description = new SwapChainDescription {
            Width = 64, Height = 64, RefreshDenominator = 1,
            Format = 28,  // DXGI_FORMAT_R8G8B8A8_UNORM
            SampleCount = 1, Usage = 0x20, BufferCount = 1,
            OutputWindow = window, Windowed = 1
        };
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, swapChain = IntPtr.Zero;
        try {
            uint level;
            int status = D3D11CreateDeviceAndSwapChain(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero,
                0, 7, ref description, out swapChain, out device, out level, out context);
            if (status < 0) Marshal.ThrowExceptionForHR(status);
            if (device == IntPtr.Zero || context == IntPtr.Zero || swapChain == IntPtr.Zero)
                throw new InvalidOperationException("Hardware D3D11 window initialization incomplete.");
            return "D3D11 hardware window, feature level 0x" + level.ToString("X");
        } finally {
            if (swapChain != IntPtr.Zero) Marshal.Release(swapChain);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }
}
