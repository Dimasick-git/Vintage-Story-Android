using Vintagestory.API.Client;
using Vintagestory.Client;
using System.Reflection;

namespace VintageStoryNX;

public static class ProfileMode
{
    public static void Show(ScreenManager manager, Action local, Action fplay)
    {
        bool restored = false;
        try
        {
            restored = LocalProfiles.TryRestoreSaved();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // The selector presents the read error and keeps account help and
            // the explicit FPlay route available. Never replace a bad profile.
            Console.WriteLine("VSNX saved local profile could not be restored: " + ex.GetType().Name);
        }
        if (restored)
        {
            Console.WriteLine("VSNX saved local profile restored");
            local();
            return;
        }
        ShowSelector(manager, local, fplay);
    }
    static void ShowSelector(ScreenManager manager, Action local, Action fplay)
    {
        typeof(ScreenManager).GetMethod("LoadScreenNoLoadCall")!.Invoke(manager, [new ProfileModeScreen(manager, local, fplay)]);
        Console.WriteLine("VSNX profile selector displayed");
    }
    public static void Change(ScreenManager manager)
    {
        Action Bind(string name) => (Action)typeof(ScreenManager).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate(typeof(Action), manager);
        ShowSelector(manager, Bind("StartMainMenu"), Bind("__VSNXLocalResumeFPlay"));
    }
    public static void ShowAccountHelp(GuiScreen login)
    {
        var manager = login.ScreenManager;
        Action back = () => typeof(ScreenManager).GetMethod("LoadScreenNoLoadCall")!.Invoke(manager, [login]);
        typeof(ScreenManager).GetMethod("LoadScreenNoLoadCall")!.Invoke(manager,
            [new ProfileModeScreen(manager, () => { }, () => { }, true, back)]);
    }
    public static string LoginCaption(string original) => LocalProfiles.IsHorizon ? LocalLan.Text("Регистрация / помощь", "Registration / help") : original;
    public static string LoginNotice(string original) => LocalProfiles.IsHorizon ? LocalLan.Text("Аккаунт FPlay: email и пароль с сайта fplay.org", "FPlay account: email and password registered at fplay.org") : original;
}

/// <summary>The game's own composer, font, input elements and shaded menu HUD.</summary>
public sealed class ProfileModeScreen : GuiScreen
{
    readonly Action local;
    readonly Action fplay;
    string nickname = string.Empty;
    string displayName = string.Empty;
    bool form;
    bool help;
    bool committing;
    readonly Action? helpBack;
    string error = string.Empty;
    public override bool ShouldDisposePreviousScreen => false;

    public ProfileModeScreen(ScreenManager manager, Action local, Action fplay, bool initialHelp = false, Action? helpBack = null) : base(manager, null!)
    {
        this.local = local; this.fplay = fplay;
        help = initialHelp; this.helpBack = helpBack;
        ShowMainMenu = false;
#if VINTAGE_ANDROID
        form = !initialHelp;
#endif
        try { var saved = LocalProfiles.ReadSaved(); nickname = saved?.Nickname ?? "Player"; displayName = saved?.DisplayName ?? string.Empty; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException) { error = ex.Message; }
        Compose();
    }
    static string T(string ru, string en) => LocalLan.Text(ru, en);
    static string Description()
    {
#if VINTAGE_ANDROID
        return T("Для одиночной игры и локальной сети.\nПрофиль сохранится на телефоне.",
            "For singleplayer and LAN.\nThis profile is stored on your phone.");
#else
        return T("Для одиночной игры и локальной сети.\nПрофиль хранится на этой SD-карте.",
            "For singleplayer and LAN.\nThis profile is stored on your SD card.");
#endif
    }
    ElementBounds Row(double y, double height = 30) => ElementBounds.Fixed(0, y, 480, height);
    void Compose()
    {
        ElementComposer?.Dispose();
        var bounds = ElementBounds.Fixed(EnumDialogArea.CenterFixed, 0, 0, 480, 460);
        var composer = ScreenManager.GuiComposers.Create("vsnx-profile-mode", ElementBounds.Fill)
            .AddShadedDialogBG(ElementBounds.Fill, false)
            .BeginChildElements(bounds)
            .AddStaticText(help ? T("Регистрация FPlay", "FPlay registration") : form ? T("Локальный профиль", "Local profile") : T("Выбор профиля", "Choose profile"), CairoFont.WhiteSmallishText(), EnumTextOrientation.Center, Row(0));
        if (help)
        {
            composer.AddStaticText(T("Откройте на телефоне или ПК:\nhttps://fplay.org/?do=register\n\nЗарегистрируйтесь на сайте FPlay, затем войдите в игре с email и паролем. Никнейм сам по себе не создаёт сетевой аккаунт.\n\nДля одиночной игры и LAN выберите локальный профиль. Официальный аккаунт Vintage Story создаётся отдельно на account.vintagestory.at.", "Open on your phone or PC:\nhttps://fplay.org/?do=register\n\nRegister on the FPlay website, then use that email and password in the game. A nickname alone does not create a network account.\n\nFor singleplayer and LAN choose Local profile. Official Vintage Story accounts are separate: account.vintagestory.at."), CairoFont.WhiteSmallText(), Row(55, 290))
                .AddButton(T("Назад", "Back"), Back, Row(380).WithFixedPadding(10, 2));
        }
        else if (form)
        {
            composer.AddStaticText(T("Никнейм (3–16: A–Z, 0–9, _)", "Nickname (3–16: A–Z, 0–9, _)"), CairoFont.WhiteSmallText(), Row(55))
                .AddTextInput(Row(85), null, null, "nickname")
                .AddStaticText(T("Прозвище (необязательно)", "Display name (optional)"), CairoFont.WhiteSmallText(), Row(130))
                .AddTextInput(Row(160), null, null, "displayname")
                .AddStaticText(Description(), CairoFont.WhiteSmallText(), Row(215, 65))
                .AddStaticText(error, CairoFont.WhiteSmallText(), Row(285, 60))
                .AddButton(T("Играть локально", "Play locally"), StartLocal, Row(360).WithFixedPadding(10, 2), EnumButtonStyle.Normal, "startlocal")
                .AddSmallButton(
#if VINTAGE_ANDROID
                    T("Войти в аккаунт", "Sign in to an account"), StartFPlay,
#else
                    T("Назад", "Back"), Back,
#endif
                    Row(410).WithFixedPadding(10, 2));
        }
        else
        {
            composer.AddStaticText(T("Одиночная игра и LAN — никнейм без регистрации.\nFPlay — обычный вход с email и паролем.", "Singleplayer and LAN: nickname, no registration.\nFPlay: sign in with your email and password."), CairoFont.WhiteSmallText(), Row(60, 75))
                .AddButton(T("Локальный профиль", "Local profile"), OpenLocal, Row(155).WithFixedPadding(10, 2))
                .AddButton(T("Аккаунт FPlay", "FPlay account"), StartFPlay, Row(215).WithFixedPadding(10, 2))
                .AddSmallButton(T("Регистрация / помощь", "Registration / help"), OpenHelp, Row(280).WithFixedPadding(10, 2))
                .AddStaticText(error, CairoFont.WhiteSmallText(), Row(330, 65));
        }
        ElementComposer = composer.EndChildElements().Compose();
        if (form && !help)
        {
            ElementComposer.GetTextInput("nickname").SetValue(nickname);
            ElementComposer.GetTextInput("displayname").SetValue(displayName);
        }
    }
    bool OpenLocal() { form = true; help = false; error = string.Empty; Compose(); return true; }
    bool OpenHelp() { help = true; Compose(); return true; }
    bool Back() { if (committing) return true; if (helpBack != null) { helpBack(); return true; } form = false; help = false; error = string.Empty; Compose(); return true; }
    bool StartFPlay()
    {
        if (committing) return true;
        committing = true;
        LocalProfiles.SelectFPlay(); fplay(); return true;
    }
    bool StartLocal()
    {
        if (committing) return true;
        nickname = ElementComposer.GetTextInput("nickname").GetText();
        displayName = ElementComposer.GetTextInput("displayname").GetText();
        try { LocalProfiles.SelectLocal(nickname, displayName); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { error = ex.Message; Compose(); return true; }
        committing = true; ElementComposer.GetButton("startlocal").Enabled = false; local(); return true;
    }
    public override void OnScreenLoaded() { }
    // The ordinary screen renderer assumes the post-login sidebar exists.
    // This selector is shown before that sidebar is initialized.
    public override void RenderToDefaultFramebuffer(float dt)
    {
        ElementComposer.Render(dt);
        ElementComposer.PostRender(dt);
    }
    public override bool OnBackPressed()
    {
#if VINTAGE_ANDROID
        if (form) return true;
#endif
        return Back();
    }
}
