using System.Runtime.InteropServices;
using HelloVideo.Infrastructure;

if (!OperatingSystem.IsWindows()) return;
var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
var root = Path.GetFullPath(Path.Combine(args[0], "win-" + arch));
if (!File.Exists(Path.Combine(root, "libvlc.dll"))) return; // Cross-target architecture is not executable on this host.
if (VlcPluginCache.IsValid(root)) return;
var clock = System.Diagnostics.Stopwatch.StartNew();
NativeLibrary.Load(Path.Combine(root, "libvlccore.dll"));
var library = NativeLibrary.Load(Path.Combine(root, "libvlc.dll"));
var create = Marshal.GetDelegateForFunctionPointer<Create>(NativeLibrary.GetExport(library, "libvlc_new"));
var release = Marshal.GetDelegateForFunctionPointer<Release>(NativeLibrary.GetExport(library, "libvlc_release"));
string[] options = ["--reset-plugins-cache", "--quiet", "--no-audio", "--vout=dummy", "--no-media-library"];
var pointers = options.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
try
{
    var instance = create(pointers.Length, pointers);
    if (instance == IntPtr.Zero) throw new InvalidOperationException("VLC cache generation failed.");
    release(instance);
    VlcPluginCache.Seal(root);
    Console.WriteLine($"VLC plugin cache generated ({arch}, {clock.ElapsedMilliseconds} ms).");
}
finally { foreach (var pointer in pointers) Marshal.FreeCoTaskMem(pointer); }

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate IntPtr Create(int count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] options);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate void Release(IntPtr instance);
