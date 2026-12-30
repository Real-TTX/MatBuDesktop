using System.Collections.Concurrent;
using MatBu.Services.Repository;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>
/// The keys of the encrypted targets, each under its <see cref="RepositoryKey.Id"/>. One gets here only after the person has kept it somewhere else or has typed it in, and it is never deleted: also when
/// its target is removed, the backups there stay.
/// </summary>
public sealed class KeyStore(AppPaths paths)
{
    private const string Folder = "keys";
    private readonly SecretStore _secrets = new(paths, "info.schmoldt.matbu.desktop.key", "MatBu.RepositoryKey"u8.ToArray());
    private readonly ConcurrentDictionary<string, RepositoryKey> _known = new();

    /// <summary>Where keys can lie as files. No backup takes them along: at another target they would open the encrypted ones.</summary>
    public IReadOnlyList<string> Folders { get; } = OperatingSystem.IsLinux()
        // The second one is that of LinuxApp, for a computer without a keyring.
        ? [Path.Combine(paths.DataFolder, Folder), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Thix", "secrets")]
        : [Path.Combine(paths.DataFolder, Folder)];

    /// <returns>Null when this computer does not have the key.</returns>
    public RepositoryKey? Find(string id)
    {
        if (!IsId(id)) return null;
        if (_known.TryGetValue(id, out var known)) return known;
        try { return _secrets.Read(id, FileOf(id)) is { } text && RepositoryKey.Parse(text) is var key && key.Id == id ? _known[id] = key : null; }
        catch (FormatException) { return null; }
    }

    /// <summary>It stands in a file at the target, where others may write, and becomes a path or part of a command.</summary>
    private static bool IsId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    /// <summary>This computer has the key: <inheritdoc cref="SecretStore.IsLocked" path="/summary"/></summary>
    public bool IsLocked(string id) => IsId(id) && !_known.ContainsKey(id) && _secrets.IsLocked(id);

    /// <inheritdoc cref="SecretStore.UnlockAsync"/>
    public Task UnlockAsync(string id) => IsLocked(id) ? _secrets.UnlockAsync(id) : Task.CompletedTask;

    /// <summary>Whoever goes on after this may encrypt with it: it was read back.</summary>
    public void Save(RepositoryKey key)
    {
        if (key.Equals(Find(key.Id))) return;
        _secrets.Save(key.Id, FileOf(key.Id), key.ToRecoveryText());
        if (!key.Equals(Find(key.Id))) throw new IOException(T("Der Schlüssel ließ sich auf diesem Computer nicht ablegen.", "The key could not be kept on this computer."));
    }

    private static string FileOf(string id) => Path.Combine(Folder, id);

    /// <summary>What a person has typed or a saved file holds.</summary>
    public static RepositoryKey Parse(string? text)
    {
        try { return RepositoryKey.Parse(text); }
        // The words of the library are German only.
        catch (FormatException)
        {
            throw new ArgumentException(string.IsNullOrWhiteSpace(text) ? T("Gib den Schlüssel ein.", "Enter the key.")
                : T("Der Schlüssel ist unvollständig oder enthält einen Tippfehler.", "The key is incomplete or has a typing error."));
        }
    }

    /// <summary>Writes the file to keep, readable only for this user where the system knows that.</summary>
    /// <param name="mayReplace">Whether the person has been asked about a file that is there already.</param>
    public static void WriteFile(RepositoryKey key, string name, string target, string file, bool mayReplace)
    {
        if (Business.ComputerPaths.IsInside(file, target)) throw new ArgumentException(T("Das ist am Ziel selbst. Wähle einen anderen Ort, sonst kann jeder mit dem Ziel alles lesen.", "This is at the target itself. Choose another place, or whoever has the target can read everything."));
        var options = new FileStreamOptions { Mode = mayReplace ? FileMode.Create : FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(file, options);
        writer.Write(ToFile(key, name));
    }

    /// <summary>The file to keep. <see cref="Parse"/> takes it as it is, and so does the command line of a MatBu.</summary>
    public static string ToFile(RepositoryKey key, string target) => string.Join("\r\n",
        "# " + string.Format(T("Wiederherstellungsschlüssel für das Ziel „{0}“ in MatBu", "Recovery key for the target “{0}” in MatBu"), target.ReplaceLineEndings(" ")),
        "# " + T("Getrennt vom Ziel aufbewahren: Ohne ihn kann niemand die Sicherungen lesen.", "Keep it apart from the target: without it nobody can read the backups."),
        "# " + T("Kennung: ", "Id: ") + key.Id, key.ToRecoveryText(), "");
}
