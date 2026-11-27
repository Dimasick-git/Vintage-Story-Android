using System.Text;
using System.Text.Json;
using Vintagestory.API.Config;

namespace VintageStoryNX;

/// <summary>Local save/LAN identity, deliberately without external credentials.</summary>
public sealed record LocalProfile(int Schema, string Uid, string Nickname, string DisplayName);

public sealed class LocalProfileStore(string directory)
{
    public string FilePath { get; } = Path.Combine(Path.GetFullPath(directory), "vsnx-localprofile.json");
    public LocalProfile? Load()
    {
        if (!File.Exists(FilePath)) return null;
        if (new FileInfo(FilePath).Length > 4096) throw new InvalidDataException("Файл локального профиля слишком большой.");
        var profile = JsonSerializer.Deserialize<LocalProfile>(File.ReadAllText(FilePath)) ?? throw new InvalidDataException("Не удалось прочитать локальный профиль.");
        if (profile.Schema != 1 || !Guid.TryParseExact(profile.Uid, "N", out _)) throw new InvalidDataException("Неизвестный формат локального профиля.");
        Validate(profile.Nickname, profile.DisplayName);
        return profile;
    }
    public LocalProfile Save(string nickname, string displayName)
    {
        nickname = nickname.Trim().Normalize(NormalizationForm.FormC);
        displayName = displayName.Trim().Normalize(NormalizationForm.FormC);
        if (displayName.Length == 0) displayName = nickname;
        Validate(nickname, displayName);
        var old = Load();
        var profile = new LocalProfile(1, old?.Uid ?? Guid.NewGuid().ToString("N"), nickname, displayName);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temporary = FilePath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, profile);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, FilePath, overwrite: true);
        return profile;
    }
    public static void Validate(string nickname, string displayName)
    {
        if (nickname == null || nickname.Length is < 3 or > 16 || nickname.Any(c => !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')))
            throw new ArgumentException("Никнейм: 3–16 латинских букв, цифр или _.");
        if (displayName == null || displayName.Length is < 1 or > 24 || displayName.Any(c => char.IsControl(c) || c is '<' or '>' or '\u2028' or '\u2029')
            || !WellFormedUnicode(displayName))
            throw new ArgumentException("Прозвище: 1–24 символа, без управляющих знаков.");
    }
    static bool WellFormedUnicode(string value)
    {
        for (int n = 0; n < value.Length; n++)
        {
            if (char.IsHighSurrogate(value[n])) { if (++n >= value.Length || !char.IsLowSurrogate(value[n])) return false; }
            else if (char.IsLowSurrogate(value[n])) return false;
        }
        return true;
    }
}

public static class LocalProfiles
{
    static bool active;
    static LocalProfile? current;
    public static bool IsHorizon => OperatingSystem.IsOSPlatform("libnx");
    public static bool IsSupported =>
#if VINTAGE_ANDROID
        OperatingSystem.IsAndroid() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VSMOBILE_LIB_DIR"));
#else
        IsHorizon || OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("VSNX_DESKTOP_LAN") == "1";
#endif
    public static bool IsActive => IsSupported && active;
    public static string PlayerUid => IsActive ? current?.Uid ?? string.Empty : string.Empty;
    // The game/LAN name is the stable ASCII nickname. The optional Unicode
    // display name labels this console's local profile; neither is an account.
    public static string PlayerName => IsActive ? current?.Nickname ?? string.Empty : string.Empty;
    public static string DisplayName => current?.DisplayName ?? string.Empty;
    public static LocalProfileStore Store => new(GamePaths.Config);
    public static LocalProfile? ReadSaved() => Store.Load();
    // Boot can restore the existing identity without rewriting its JSON or
    // inventing an external session. Explicit mode changes use the selector.
    public static bool TryRestoreSaved()
    {
        if (!IsSupported) return false;
        var profile = ReadSaved();
        if (profile == null) return false;
        current = profile;
        active = true;
        return true;
    }
    public static void SelectLocal(string nickname, string displayName)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Local profile mode requires a supported port.");
        var profile = Store.Save(nickname, displayName);
        current = profile;
        active = true;
    }
    public static void SelectFPlay() { active = false; current = null; }
}
