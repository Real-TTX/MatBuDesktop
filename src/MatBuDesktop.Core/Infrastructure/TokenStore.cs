using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>
/// Keeps the token of this computer where only this user can read it: on Windows encrypted by the system (DPAPI) in the data folder, on a Mac in the keychain, on Linux in the keyring of the desktop. With a
/// separate data folder (<see cref="AppPaths.IsSeparate"/>) on a Mac it is a file only the user can read.
/// </summary>
public sealed class TokenStore(AppPaths paths)
{
    private const string Service = "info.schmoldt.matbu.desktop";
    private static readonly byte[] Entropy = "MatBu.DeviceToken"u8.ToArray();
    private string TokenFile => Path.Combine(paths.DataFolder, "device.token");
    private bool UsesKeychain => OperatingSystem.IsMacOS() && !paths.IsSeparate;

    public void Save(string token)
    {
        if (OperatingSystem.IsLinux() && !paths.IsSeparate)
        {
            Business.LinuxApp.SaveSecret(Service, Environment.UserName, token);
            return;
        }
        if (UsesKeychain)
        {
            // Over the input, not as an argument: every program can see the arguments of the others.
            RunSecurity($"add-generic-password -U -a \"{Environment.UserName}\" -s {Service} -w {token}\n");
            return;
        }
        Directory.CreateDirectory(paths.DataFolder);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(TokenFile, options);
        stream.Write(OperatingSystem.IsWindows() ? Protect(token) : Encoding.UTF8.GetBytes(token));
    }

    public string? Read()
    {
        try
        {
            if (OperatingSystem.IsLinux() && !paths.IsSeparate) return Business.LinuxApp.ReadSecret(Service, Environment.UserName);
            if (UsesKeychain) return RunSecurity($"find-generic-password -a \"{Environment.UserName}\" -s {Service} -w\n").Trim() is { Length: > 0 } found ? found : null;
            if (!File.Exists(TokenFile)) return null;
            var content = File.ReadAllBytes(TokenFile);
            return OperatingSystem.IsWindows() ? Unprotect(content) : Encoding.UTF8.GetString(content);
        }
        // Another user or a restored disk: this computer has to be connected again.
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Delete()
    {
        if (OperatingSystem.IsLinux() && !paths.IsSeparate) Business.LinuxApp.DeleteSecret(Service, Environment.UserName);
        else if (UsesKeychain) RunSecurity($"delete-generic-password -a \"{Environment.UserName}\" -s {Service}\n");
        else File.Delete(TokenFile);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) => ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data) => Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));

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
