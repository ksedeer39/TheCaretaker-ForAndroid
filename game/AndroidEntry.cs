// ============================================================================
//  AndroidEntry.cs — точка входу для Android (компілюється лише з символом ANDROID).
//
//  Схема запуску:
//    NativeActivity -> libmain.so (C-шим + raylib + native_app_glue) -> main() -> dlopen("libcaretaker.so")
//    -> caretaker_main() (цей метод, C# NativeAOT) -> new Game().Run()
//  Raylib-cs викликає функції raylib через P/Invoke "raylib"; на Android вони лежать усередині libmain.so,
//  тому нижче ми підміняємо пошук бібліотеки.
// ============================================================================
#if ANDROID
using System.Reflection;
using System.Runtime.InteropServices;
using Raylib_cs;

namespace StealthHorror;

public static class AndroidEntry
{
    [UnmanagedCallersOnly(EntryPoint = "caretaker_main")]
    public static int CaretakerMain()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(Raylib).Assembly, ResolveNative);
            new Game().Run();
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText("crash_log.txt", ex.ToString()); } catch { }
            return 1;
        }
    }

    private static IntPtr ResolveNative(string name, Assembly asm, DllImportSearchPath? path)
    {
        if (name != "raylib" && !name.StartsWith("libraylib", StringComparison.Ordinal)) return IntPtr.Zero;
        foreach (var lib in new[] { "libmain.so", "libraylib.so" })
            if (NativeLibrary.TryLoad(lib, out IntPtr h)) return h;
        return IntPtr.Zero;
    }
}
#endif
