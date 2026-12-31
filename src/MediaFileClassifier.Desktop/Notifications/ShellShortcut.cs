using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Reads and writes the notification identity of a shortcut (<c>.lnk</c>). Velopack's own <c>ShellLink</c> opens an existing
/// shortcut only for reading (MFC-1243). Failures throw a <see cref="COMException"/> or an I/O exception.
/// </summary>
internal static unsafe partial class ShellShortcut
{
    private const uint ClsctxInprocServer = 1;
    private const uint ReadWrite = 2;
    private const ushort TypeString = 31;
    private const ushort TypeClassId = 72;

    private static readonly Guid ShellLinkClassId = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid PersistFileId = typeof(IPersistFile).GUID;
    private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly PropertyKey AppIdKey = new(AppUserModel, 5);
    private static readonly PropertyKey ActivatorKey = new(AppUserModel, 26);

    /// <summary>
    /// Reads a shortcut's identity.
    /// </summary>
    /// <param name="path">The shortcut.</param>
    /// <returns>Its app ID and COM class, each <see langword="null"/> when it has none.</returns>
    public static (string? AppId, Guid? ClassId) Read(string path)
    {
        var file = Create();
        Marshal.ThrowExceptionForHR(file.Load(path, 0));
        var store = (IPropertyStore)file;
        return (
            Get(store, AppIdKey, value => value.Type == TypeString ? Marshal.PtrToStringUni(value.Pointer) : null),
            Get(store, ActivatorKey, value => value.Type == TypeClassId ? *(Guid*)value.Pointer : (Guid?)null));
    }

    /// <summary>
    /// Writes a shortcut's identity and keeps the rest of it.
    /// </summary>
    /// <param name="path">The shortcut.</param>
    /// <param name="appId">The app ID.</param>
    /// <param name="classId">The COM class.</param>
    /// <param name="newTarget">For a shortcut that doesn't exist yet: the program it starts.</param>
    public static void Write(string path, string appId, Guid classId, string? newTarget = null)
    {
        var file = Create();
        if (newTarget is null)
        {
            Marshal.ThrowExceptionForHR(file.Load(path, ReadWrite));
        }
        else
        {
            Marshal.ThrowExceptionForHR(((IShellLink)file).SetPath(newTarget));
        }

        var store = (IPropertyStore)file;
        fixed (char* text = appId)
        {
            Marshal.ThrowExceptionForHR(store.SetValue(AppIdKey, new PropVariant { Type = TypeString, Pointer = (nint)text }));
        }

        Marshal.ThrowExceptionForHR(store.SetValue(ActivatorKey, new PropVariant { Type = TypeClassId, Pointer = (nint)(&classId) }));
        Marshal.ThrowExceptionForHR(store.Commit());
        Marshal.ThrowExceptionForHR(file.Save(path, 1));
    }

    private static T Get<T>(IPropertyStore store, PropertyKey key, Func<PropVariant, T> read)
    {
        Marshal.ThrowExceptionForHR(store.GetValue(key, out var value));
        try
        {
            return read(value);
        }
        finally
        {
            _ = PropVariantClear(ref value);
        }
    }

    private static IPersistFile Create()
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(ShellLinkClassId, 0, ClsctxInprocServer, PersistFileId, out var file));
        return file;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out IPersistFile file);

    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(ref PropVariant value);
}

/// <summary><c>PROPERTYKEY</c>.</summary>
/// <param name="Format">The property's set.</param>
/// <param name="Id">Its number in the set.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct PropertyKey(Guid Format, uint Id);

/// <summary><c>PROPVARIANT</c>, for the types that hold a pointer.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Type;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public nint Pointer;
    public nint Rest;
}

/// <summary>The shell's <c>IPropertyStore</c>, in vtable order.</summary>
[GeneratedComInterface]
[Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
internal partial interface IPropertyStore
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int GetAt(uint index, out PropertyKey key);

    [PreserveSig]
    int GetValue(in PropertyKey key, out PropVariant value);

    [PreserveSig]
    int SetValue(in PropertyKey key, in PropVariant value);

    [PreserveSig]
    int Commit();
}

/// <summary><c>IPersistFile</c>, in vtable order with the <c>GetClassID</c> of <c>IPersist</c>.</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-c000-000000000046")]
internal partial interface IPersistFile
{
    [PreserveSig]
    int GetClassId(out Guid classId);

    [PreserveSig]
    int IsDirty();

    [PreserveSig]
    int Load(string path, uint mode);

    [PreserveSig]
    int Save(string path, int remember);

    [PreserveSig]
    int SaveCompleted(string path);

    [PreserveSig]
    int GetCurFile(out nint path);
}

/// <summary>The shell's <c>IShellLinkW</c>, in vtable order. Only <see cref="SetPath"/> is used; the rest take raw pointers.</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214f9-0000-0000-c000-000000000046")]
internal partial interface IShellLink
{
    [PreserveSig]
    int GetPath(nint file, int size, nint data, uint flags);

    [PreserveSig]
    int GetIdList(out nint list);

    [PreserveSig]
    int SetIdList(nint list);

    [PreserveSig]
    int GetDescription(nint name, int size);

    [PreserveSig]
    int SetDescription(nint name);

    [PreserveSig]
    int GetWorkingDirectory(nint directory, int size);

    [PreserveSig]
    int SetWorkingDirectory(nint directory);

    [PreserveSig]
    int GetArguments(nint arguments, int size);

    [PreserveSig]
    int SetArguments(nint arguments);

    [PreserveSig]
    int GetHotkey(out ushort hotkey);

    [PreserveSig]
    int SetHotkey(ushort hotkey);

    [PreserveSig]
    int GetShowCommand(out int command);

    [PreserveSig]
    int SetShowCommand(int command);

    [PreserveSig]
    int GetIconLocation(nint path, int size, out int index);

    [PreserveSig]
    int SetIconLocation(nint path, int index);

    [PreserveSig]
    int SetRelativePath(nint path, uint reserved);

    [PreserveSig]
    int Resolve(nint window, uint flags);

    [PreserveSig]
    int SetPath(string file);
}
