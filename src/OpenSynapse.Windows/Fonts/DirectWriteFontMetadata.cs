using System.Runtime.InteropServices;
using System.Text;

namespace OpenSynapse.Windows.Fonts;

internal static class DirectWriteFontMetadata
{
    private const int Win32FamilyNames = 11;
    private const int TypographicFamilyNames = 13;

    internal static IReadOnlyList<string> ReadFamilies(string path)
    {
        IDWriteFactory? factory = null;
        IDWriteFontFile? file = null;
        try
        {
            var iid = typeof(IDWriteFactory).GUID;
            DWriteCreateFactory(1, ref iid, out factory);
            factory.CreateFontFileReference(path, IntPtr.Zero, out file);
            file.Analyze(out var supported, out _, out var faceType, out var faceCount);
            if (!supported || faceCount == 0) return Array.Empty<string>();

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (uint index = 0; index < faceCount; index++)
            {
                factory.CreateFontFace(faceType, 1, [file], index, 0, out var face);
                try
                {
                    var metadata = (IDWriteFontFace3)face;
                    metadata.GetFamilyNames(out var familyNames);
                    AddNames(familyNames, names);
                    // Win32 names match GDI's picker; typographic names alone can differ.
                    foreach (var id in new[] { Win32FamilyNames, TypographicFamilyNames })
                    {
                        metadata.GetInformationalStrings(id, out var aliases, out _);
                        AddNames(aliases, names);
                    }
                }
                finally { Marshal.ReleaseComObject(face); }
            }
            return names.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception exception) when (
            exception is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Partial metadata must never select an unrelated installed family.
            return Array.Empty<string>();
        }
        finally
        {
            if (file is not null) Marshal.ReleaseComObject(file);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static void AddNames(IDWriteLocalizedStrings? strings, HashSet<string> names)
    {
        if (strings is null) return;
        try
        {
            for (uint index = 0; index < strings.GetCount(); index++)
            {
                strings.GetStringLength(index, out var length);
                var value = new StringBuilder(checked((int)length + 1));
                strings.GetString(index, value, (uint)value.Capacity);
                if (!string.IsNullOrWhiteSpace(value.ToString())) names.Add(value.ToString());
            }
        }
        finally { Marshal.ReleaseComObject(strings); }
    }

    [DllImport("dwrite.dll", PreserveSig = false)]
    private static extern void DWriteCreateFactory(uint type, ref Guid iid, out IDWriteFactory factory);

    // Vtable gaps follow the Windows SDK dwrite.h/dwrite_1.h/dwrite_2.h/dwrite_3.h ABI.
    [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFactory
    {
        void _VtblGap1_4();
        void CreateFontFileReference([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr lastWriteTime, out IDWriteFontFile file);
        void _VtblGap2_1();
        void CreateFontFace(int type, uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IDWriteFontFile[] files,
            uint index, uint simulations, out IDWriteFontFace face);
    }

    [ComImport, Guid("739d886a-cef5-47dc-8769-1a8b41bebbb0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFile
    {
        void _VtblGap1_2();
        void Analyze([MarshalAs(UnmanagedType.Bool)] out bool supported, out int fileType, out int faceType, out uint count);
    }

    [ComImport, Guid("5f49804d-7024-4d43-bfa9-d25984f53849"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFace { }

    [ComImport, Guid("D37D7598-09BE-4222-A236-2081341CC1F2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFace3
    {
        void _VtblGap1_37();
        void GetFamilyNames(out IDWriteLocalizedStrings names);
        void _VtblGap2_1();
        void GetInformationalStrings(int id, out IDWriteLocalizedStrings? names, [MarshalAs(UnmanagedType.Bool)] out bool exists);
    }

    [ComImport, Guid("08256209-099a-4b34-b86d-c22b110e7771"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteLocalizedStrings
    {
        [PreserveSig] uint GetCount();
        void _VtblGap1_3();
        void GetStringLength(uint index, out uint length);
        void GetString(uint index, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, uint size);
    }
}
