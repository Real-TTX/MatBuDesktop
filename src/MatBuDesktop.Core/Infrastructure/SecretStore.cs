using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>
/// Keeps secrets where only this user can read them: on Windows encrypted by the system (DPAPI) in the data folder, on a Mac in the keychain, on Linux in the keyring of the desktop. With a
/// separate data folder (<see cref="AppPaths.IsSeparate"/>) on a Mac or Linux they are files only the user can read.
/// </summary>
internal sealed class SecretStore(AppPaths paths, string service, byte[] entropy)
{
    private bool UsesKeyring => OperatingSystem.IsLinux() && !paths.IsSeparate;
    private bool UsesKeychain => OperatingSystem.IsMacOS() && !paths.IsSeparate;

    /// <param name="account">Which secret of the service it is. It becomes part of a command: only what this program has made or checked.</param>
    /// <param name="file">Where it lies in the data folder when it is a file.</param>
    public void Save(string account, string file, string secret)
    {
        if (OperatingSystem.IsLinux() && UsesKeyring)
        {
            Business.LinuxApp.SaveSecret(service, account, secret);
            return;
        }
        if (UsesKeychain)
        {
            // Over the input, not as an argument: every program can see the arguments of the others.
            RunSecurity($"add-generic-password -U -a \"{account}\" -s {service} -w {secret}\n");
            return;
        }
        var path = Path.Combine(paths.DataFolder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Beside the old one first: a power cut never leaves half of it.
        File.Delete(path + ".new");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(path + ".new", options))
        {
            stream.Write(OperatingSystem.IsWindows() ? Protect(secret) : Encoding.UTF8.GetBytes(secret));
            stream.Flush(flushToDisk: true);
        }
        File.Move(path + ".new", path, overwrite: true);
    }

    /// <returns>Null when there is none, or none this user can read: another user, a restored disk.</returns>
    public string? Read(string account, string file)
    {
        try
        {
            if (OperatingSystem.IsLinux() && UsesKeyring) return Business.LinuxApp.ReadSecret(service, account);
            if (UsesKeychain) return RunSecurity($"find-generic-password -a \"{account}\" -s {service} -w\n").Trim() is { Length: > 0 } found ? found : null;
            var path = Path.Combine(paths.DataFolder, file);
            if (!File.Exists(path)) return null;
            var content = File.ReadAllBytes(path);
            return OperatingSystem.IsWindows() ? Unprotect(content) : Encoding.UTF8.GetString(content);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Linux: it is there, but in a closed keyring: a computer that signs in without a password has one. Never asks for its password.</summary>
    public bool IsLocked(string account) => OperatingSystem.IsLinux() && UsesKeyring && Business.LinuxApp.IsSecretLocked(service, account);

    /// <summary>The desktop asks for the password of a closed keyring while the thread of the window goes on. <see cref="Read"/> does not wait there after that.</summary>
    public Task UnlockAsync(string account) => OperatingSystem.IsLinux() && UsesKeyring ? Business.LinuxApp.UnlockAsync(service, account) : Task.CompletedTask;

    public void Delete(string account, string file)
    {
        if (OperatingSystem.IsLinux() && UsesKeyring) Business.LinuxApp.DeleteSecret(service, account);
        else if (UsesKeychain) RunSecurity($"delete-generic-password -a \"{account}\" -s {service}\n");
        else File.Delete(Path.Combine(paths.DataFolder, file));
    }

    [SupportedOSPlatform("windows")]
    private byte[] Protect(string secret) => ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private string Unprotect(byte[] data) => Encoding.UTF8.GetString(ProtectedData.Unprotect(data, entropy, DataProtectionScope.CurrentUser));

    private static string RunSecurity(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/security", "-i") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new IOException("The keychain could not be opened.");
        process.StandardInput.Write(command);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        error.Wait();
        return output;
    }
}
