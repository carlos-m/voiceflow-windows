using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using VoiceFlow.Core.Abstractions;

namespace VoiceFlow.Windows;

/// <summary>
/// Windows Credential Manager storage. Credentials are generic credentials scoped to the current
/// user and persisted in the OS vault; VoiceFlow never writes secrets to disk itself.
/// </summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    public Task<string?> GetAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult(Read(target));

    public Task SetAsync(string target, string secret, string accountName, CancellationToken cancellationToken = default)
    {
        Write(target, secret, accountName);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult(Delete(target));

    public bool Exists(string target) => Read(target) is not null;

    private static string? Read(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        if (!NativeMethods.CredReadW(target, CredTypeGeneric, 0, out var pointer) || pointer == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NativeMethods.ERROR_NOT_FOUND)
            {
                return null;
            }

            throw new Win32Exception(error, "Windows Credential Manager could not read the stored credential.");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeMethods.Credential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return null;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }
        finally
        {
            NativeMethods.CredFree(pointer);
        }
    }

    private static void Write(string target, string secret, string accountName)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("A credential target is required.", nameof(target));
        }

        if (string.IsNullOrEmpty(secret))
        {
            throw new ArgumentException("The secret cannot be empty.", nameof(secret));
        }

        var bytes = Encoding.UTF8.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeMethods.Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlob = blob,
                CredentialBlobSize = (uint)bytes.Length,
                Persist = CredPersistLocalMachine,
                UserName = string.IsNullOrWhiteSpace(accountName) ? "VoiceFlow" : accountName,
                Comment = "VoiceFlow AI provider credential",
            };

            if (!NativeMethods.CredWriteW(ref credential, 0))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Windows Credential Manager could not store the credential.");
            }
        }
        finally
        {
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
        }
    }

    private static bool Delete(string target)
    {
        if (!NativeMethods.CredDeleteW(target, CredTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NativeMethods.ERROR_NOT_FOUND)
            {
                return false;
            }

            throw new Win32Exception(error, "Windows Credential Manager could not delete the credential.");
        }

        return true;
    }
}

