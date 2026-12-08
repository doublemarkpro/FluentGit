using System.ComponentModel;
using System.Runtime.InteropServices;
using FluentGit.Core;

namespace FluentGit;

internal static class HostedCredentials
{
    private static string Key(HostedProject project) => "FluentGit.HostedApi/" + project.CredentialScope;
    private const int Missing = 1168;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string? Target, Comment;
        public long LastWritten;
        public uint Bytes;
        public IntPtr Blob;
        public uint Persistence, AttributeCount;
        public IntPtr Attributes;
        public string? Alias, User;
    }
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr value);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential value, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(IntPtr data);

    internal static HostedApiCredential? Read(HostedProject project)
    {
        if (!CredRead(Key(project), 1, 0, out var stored))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == Missing) return null;
            throw new Win32Exception(error);
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(stored);
            return new(cred.User ?? "", Marshal.PtrToStringUni(cred.Blob, (int)cred.Bytes / 2) ?? "");
        }
        finally { CredFree(stored); }
    }

    internal static void Save(HostedProject project, HostedApiCredential secret)
    {
        if (string.IsNullOrWhiteSpace(secret.Token) || secret.Token.Any(char.IsControl))
            throw new ArgumentException(L.Text("请输入有效的访问令牌。"));
        var data = Marshal.StringToHGlobalUni(secret.Token);
        try
        {
            var stored = new Credential { Type = 1, Target = Key(project), User = secret.Login, Blob = data,
                Bytes = checked((uint)secret.Token.Length * 2), Persistence = 2 };
            if (!CredWrite(ref stored, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(data); }
    }
    internal static void Remove(HostedProject project)
    {
        if (CredDelete(Key(project), 1, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != Missing) throw new Win32Exception(error);
    }
}
