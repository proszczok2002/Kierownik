using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Kierownik;

internal readonly record struct PowerRequest(bool Restart, uint DelaySeconds)
{
    public const uint MaximumDelaySeconds = 315_360_000;

    public string Question
    {
        get
        {
            string action = Restart ? "Zrestartować Windows" : "Wyłączyć komputer";
            return DelaySeconds == 0 ? action : $"{action} za {DelaySeconds} s";
        }
    }
}

internal static class WindowsPower
{
    private const uint PlannedShutdown = 0x80000000;
    private const uint PrivilegeEnabled = 0x00000002;
    private const int SecurityImpersonation = 2;
    private const int ImpersonationToken = 2;

    public static void Request(PowerRequest request)
    {
        WithShutdownPrivilege(() =>
        {
            string message = request.Restart ? "Kierownik: zaplanowany restart Windows." :
                "Kierownik: zaplanowane wyłączenie komputera.";
            // A positive shutdown.exe timeout forces applications to close. The Win32 API controls this separately.
            if (!InitiateSystemShutdownExW(null, message, request.DelaySeconds, false, request.Restart, PlannedShutdown))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        });
    }

    internal static void WithShutdownPrivilege(Action action)
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate);
        const TokenAccessLevels access = TokenAccessLevels.Impersonate | TokenAccessLevels.Query |
            TokenAccessLevels.AdjustPrivileges;
        if (!DuplicateTokenEx(identity.AccessToken, access, IntPtr.Zero,
                SecurityImpersonation, ImpersonationToken, out var token))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        using (token)
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var shutdownPrivilege))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var privileges = new TokenPrivileges(1, shutdownPrivilege, PrivilegeEnabled);
            bool adjusted = AdjustTokenPrivileges(token, false, in privileges, 0, IntPtr.Zero, IntPtr.Zero);
            int error = Marshal.GetLastPInvokeError();
            if (!adjusted || error != 0)
                throw new Win32Exception(error);

            WindowsIdentity.RunImpersonated(token, action);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Luid
    {
        private readonly uint lowPart;
        private readonly int highPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct TokenPrivileges(uint count, Luid luid, uint attributes)
    {
        private readonly uint privilegeCount = count;
        private readonly Luid privilege = luid;
        private readonly uint privilegeAttributes = attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle source, TokenAccessLevels access,
        IntPtr attributes, int level, int type, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        in TokenPrivileges privileges, uint bufferSize, IntPtr previous, IntPtr returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitiateSystemShutdownExW(string? machine, string message, uint seconds,
        [MarshalAs(UnmanagedType.Bool)] bool forceAppsClosed, [MarshalAs(UnmanagedType.Bool)] bool reboot, uint reason);
}
