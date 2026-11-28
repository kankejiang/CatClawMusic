using System.Runtime.InteropServices;
using System.Text;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 用系统自带的 d3dcompiler_47.dll（D3DCompile）把 HLSL 编成 D2D 可用的像素着色器字节码。
/// 这样不依赖 Windows SDK 的 fxc.exe，也不依赖 Win2D 的 CanvasEffect（1.4.0 的 winmd 里已没有这个类型）。
///
/// 返回的 ID3DBlob 用「原始指针 + vtable 槽位」调用，不走 ComImport 封送：
/// 实测 ComImport 接口方式在这里会触发 coreclr 访问冲突，指针方式行为确定。
/// </summary>
internal static class ShaderCompiler
{
    private const uint D3DCOMPILE_ENABLE_STRICTNESS = 1u << 11;
    private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1u << 15;

    // IUnknown 布局：0 QueryInterface / 1 AddRef / 2 Release；ID3DBlob：3 GetBufferPointer / 4 GetBufferSize
    private const int SlotRelease = 2;
    private const int SlotGetBufferPointer = 3;
    private const int SlotGetBufferSize = 4;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetBufferPointerFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nuint GetBufferSizeFn(IntPtr self);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    private static extern int D3DCompile(
        byte[] pSrcData,
        nuint SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1,
        uint Flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    private static T Fn<T>(IntPtr com, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size));

    private static void Release(IntPtr com)
        => Fn<ReleaseFn>(com, SlotRelease)(com);

    private static byte[] ToBytes(IntPtr blob)
    {
        var getPtr = Fn<GetBufferPointerFn>(blob, SlotGetBufferPointer);
        var getSize = Fn<GetBufferSizeFn>(blob, SlotGetBufferSize);
        int size = (int)getSize(blob);
        var bytes = new byte[size];
        Marshal.Copy(getPtr(blob), bytes, 0, size);
        return bytes;
    }

    /// <summary>把源文件编译成 ps_4_0 字节码。失败时抛出带着色器错误行的异常。</summary>
    public static byte[] Compile(string source, string entryPoint, string sourceName)
    {
        byte[] src = Encoding.UTF8.GetBytes(source);
        int hr = D3DCompile(
            src,
            (nuint)src.Length,
            sourceName,
            IntPtr.Zero,
            IntPtr.Zero,
            entryPoint,
            "ps_4_0",
            D3DCOMPILE_ENABLE_STRICTNESS | D3DCOMPILE_OPTIMIZATION_LEVEL3,
            0,
            out var code,
            out var errors);

        string? errorText = null;
        if (errors != IntPtr.Zero)
        {
            errorText = Marshal.PtrToStringAnsi(Fn<GetBufferPointerFn>(errors, SlotGetBufferPointer)(errors));
            Release(errors);
        }

        try
        {
            if (hr != 0 || code == IntPtr.Zero)
                throw new InvalidOperationException($"HLSL 编译失败（{sourceName}）：0x{hr:X8} {errorText}");

            return ToBytes(code);
        }
        finally
        {
            if (code != IntPtr.Zero) Release(code);
        }
    }

    /// <summary>读取随应用输出的 HLSL 源文件。</summary>
    public static string ReadSource(string relativePath)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relativePath));
}
