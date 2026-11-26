using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using OpenTK.Windowing.Desktop;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

internal static class Program
{
    private static readonly string Root = AppContext.BaseDirectory;
    private static readonly string Profile = Path.Combine(
        Environment.GetEnvironmentVariable("HOME") ?? throw new InvalidOperationException("HOME is unset"),
        "VintageStoryData");

    public static int Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += Resolve;
        try
        {
            Directory.CreateDirectory(Profile);
            Directory.SetCurrentDirectory(Root);
            return Run(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name) || Path.GetFileName(name.Name) != name.Name) return null;
        foreach (string dir in new[] { Root, Path.Combine(Root, "Lib"), Path.Combine(Root, "Mods") })
        {
            string path = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        string libraryPath = Environment.GetEnvironmentVariable("VSMOBILE_LIB_DIR")
            ?? throw new InvalidOperationException("Native library directory is unset");
        string xPlatformAssembly = Path.Combine(Root, "Lib", "xplatforminterface.dll");
        var platform = AssemblyLoadContext.Default.LoadFromAssemblyPath(xPlatformAssembly);
        var binding = platform.GetType("VSPlatform.XPlatformInterfaces", throwOnError: true)!
            .GetField("Instance", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException("Vintage Story platform interface");
        binding.SetValue(null, new AndroidGamePlatform(Profile));
        GLFWProvider.CheckForMainThread = false;
        GLFWProvider.HonorOpenTK4UseWayland = false;
        OpenTK.Audio.OpenAL.OpenALLibraryNameContainer.OverridePath = Path.Combine(libraryPath, "libopenal.so");
        var client = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Root, "Vintagestory.dll"));
        var entry = client.EntryPoint ?? throw new MissingMethodException("Vintage Story client entry point");
        Console.WriteLine($"Vintage Story Android host, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}");
        string[] arguments = ["--dataPath", Profile, .. args];
        entry.Invoke(null, [arguments]);
        return 0;
    }
}

internal sealed class AndroidGamePlatform(string profile) : IXPlatformInterface
{
    private string clipboard = "";
    public GameWindow Window { get; set; } = null!;
    public bool ConfirmMessageBox(string title, string text)
    {
        ShowMessageBox(title, text);
        return false;
    }

    public void ShowMessageBox(string title, string text) => Console.Error.WriteLine(title + ": " + text);
    public void SetClipboardText(string text) => clipboard = text ?? "";
    public string GetClipboardText() => clipboard;

    public Size2i GetScreenSize()
    {
        if (Window?.ClientSize is { X: > 0, Y: > 0 } size)
            return new Size2i(size.X, size.Y);
        _ = int.TryParse(Environment.GetEnvironmentVariable("VSMOBILE_WIDTH"), out var width);
        _ = int.TryParse(Environment.GetEnvironmentVariable("VSMOBILE_HEIGHT"), out var height);
        return new Size2i(width > 0 ? width : 1280, height > 0 ? height : 720);
    }

    public IAviWriter GetAviWriter(int recordingBufferSize, double framerate, string codeccode) =>
        throw new PlatformNotSupportedException("AVI recording is unavailable on Android");
    public AvailableCodec[] AvailableCodecs() => [];
    public string GetCpuInfo() => RuntimeInformation.ProcessArchitecture.ToString();
    public long GetRamCapacity() => (long.TryParse(Environment.GetEnvironmentVariable("VSMOBILE_MEMORY"), out var bytes)
        ? bytes : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) / 1024;
    public long GetFreeDiskSpace(string filepath)
    {
        string directory = Path.GetFullPath(filepath);
        while (!Directory.Exists(directory))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException(filepath);
        if (StatVfs(directory, out var stats) != 0)
            throw new IOException($"Could not check free space for {directory} (errno {Marshal.GetLastPInvokeError()})");
        return checked((long)(stats.AvailableBlocks * stats.FragmentSize));
    }

    [DllImport("libc.so", EntryPoint = "statvfs", SetLastError = true)]
    private static extern int StatVfs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileSystemStats stats);

    // Bionic's ARM64 statvfs uses 11 64-bit fields followed by 6 reserved uint32s.
    [StructLayout(LayoutKind.Sequential, Size = 112)]
    private struct FileSystemStats
    {
        public ulong BlockSize, FragmentSize, TotalBlocks, FreeBlocks, AvailableBlocks;
    }
    public void FocusWindow() { }

    public void MoveFileToRecyclebin(string filepath)
    {
        string source = Path.GetFullPath(filepath);
        string relative = Path.GetRelativePath(profile, source);
        if (relative == "." || Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith("../", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Only the Android profile can be moved to Trash.");
        if (!File.Exists(source)) return;
        for (string? path = source; path != null && path != profile; path = Path.GetDirectoryName(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Linked paths cannot be moved to Trash.");
        string trash = Path.Combine(profile, "Trash");
        Directory.CreateDirectory(trash);
        if ((File.GetAttributes(trash) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Trash must be a directory.");
        File.Move(source, Path.Combine(trash, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(source)));
    }
}
