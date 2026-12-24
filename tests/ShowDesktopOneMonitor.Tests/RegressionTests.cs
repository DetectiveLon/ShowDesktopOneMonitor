using System.Drawing;
using FrigoTab;
using ShowDesktopOneMonitor;
using Xunit;

namespace ShowDesktopOneMonitor.Tests;

public class ScreenResolverTests
{
    private static readonly Rectangle[] TwoScreens =
    {
        new Rectangle(0, 0, 1920, 1080),
        new Rectangle(1920, 0, 1280, 1024),
    };

    [Fact]
    public void CursorInsideSecondScreenResolvesToIt()
    {
        Assert.Equal(1, ScreenResolver.ResolveIndex(TwoScreens, new Point(2000, 100)));
    }

    [Fact]
    public void CursorOnRemovedMonitorDoesNotThrowAndFallsBackToNearest()
    {
        // Issue #22 / screenshot crash: cursor/screen state from a monitor that
        // was disconnected. Old code used Array.IndexOf and could get -1,
        // then indexed the state array with it.
        var index = ScreenResolver.ResolveIndex(TwoScreens, new Point(5000, 5000));
        Assert.InRange(index, 0, TwoScreens.Length - 1);
    }

    [Fact]
    public void StaleIndexIsClampedWhenMonitorCountShrinks()
    {
        Assert.Equal(0, ScreenResolver.ClampIndex(1, 1));
        Assert.Equal(0, ScreenResolver.ClampIndex(-1, 2));
        Assert.Equal(1, ScreenResolver.ClampIndex(99, 2));
        Assert.Equal(-1, ScreenResolver.ClampIndex(0, 0));
    }

    [Fact]
    public void EmptyScreenListReturnsMinusOneWhichCallerMustGuard()
    {
        Assert.Equal(-1, ScreenResolver.ResolveIndex(Array.Empty<Rectangle>(), new Point(0, 0)));
    }
}

public class ToggleLogicTests
{
    private static WindowSnapshot W(int handle, bool minimized) => new((IntPtr)handle, minimized);

    [Fact]
    public void FirstPressMinimizes()
    {
        Assert.Equal(ToggleAction.Minimize,
            ToggleLogic.Decide(new[] { W(1, false), W(2, false) }, null));
    }

    [Fact]
    public void SecondPressWithSameWindowsAllMinimizedRestores()
    {
        // previous holds the windows the last press minimized.
        var previous = new[] { W(1, true), W(2, true) };
        var current = new[] { W(1, true), W(2, true) };
        Assert.Equal(ToggleAction.Restore, ToggleLogic.Decide(current, previous));
    }

    [Fact]
    public void NewWindowOpenedWhileMinimizedRestoresPreviousSetOnly()
    {
        var previous = new[] { W(1, true) };
        var current = new[] { W(1, true), W(2, false) };
        Assert.Equal(ToggleAction.Restore, ToggleLogic.Decide(current, previous));
    }

    [Fact]
    public void UnminimizableWindowDoesNotBlockRestore()
    {
        // Live regression: an elevated app's window (Discord on the
        // primary monitor) ignores ShowWindow and stays visible forever.
        // Restore must be based on the windows we actually minimized.
        var previous = new[] { W(2, true) };
        var current = new[] { W(1, false), W(2, true) };
        Assert.Equal(ToggleAction.Restore, ToggleLogic.Decide(current, previous));
    }

    [Fact]
    public void PreviousWindowsAllClosedMeansMinimize()
    {
        var previous = new[] { W(1, true) };
        var current = new[] { W(2, false) };
        Assert.Equal(ToggleAction.Minimize, ToggleLogic.Decide(current, previous));
    }

    [Fact]
    public void UserManuallyRestoredOneWindowMeansMinimizeAgain()
    {
        var previous = new[] { W(1, true), W(2, true) };
        var current = new[] { W(1, true), W(2, false) };
        Assert.Equal(ToggleAction.Minimize, ToggleLogic.Decide(current, previous));
    }
}

public class WinDHookLogicTests
{
    private static WinDDecision Down(
        WinDHookState state, int vk,
        bool leftWin = false, bool rightWin = false, bool repeat = false) =>
        WinDHookLogic.OnKeyDown(state, vk, leftWin, rightWin, repeat);

    private static WinDDecision Up(WinDHookState state, int vk) =>
        WinDHookLogic.OnKeyUp(state, vk);

    [Fact]
    public void ShiftDAloneNeverTriggersWinD()
    {
        // Issue #20: after Win+L unlock, tracked Win state went stale and
        // plain Shift+D fired. Triggering trusts only live async Win state.
        var state = new WinDHookState();
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkD));
        Assert.False(state.SwallowDUp);
        Assert.Equal(WinDDecision.PassThrough, Up(state, WinDHook.VkD));
    }

    [Fact]
    public void WinPlusDFirstPressTriggersAndSwallowsOnlyD()
    {
        var state = new WinDHookState();
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkLWin, leftWin: true));
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.True(state.LeftWinDown);
        Assert.True(state.LeftWinNeedsMask);
        Assert.False(state.RightWinNeedsMask);
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
    }

    [Fact]
    public void WinPlusDAutoRepeatIsSwallowedWithoutRetriggering()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.Equal(WinDDecision.Swallow, Down(state, WinDHook.VkD, leftWin: true, repeat: true));
        Assert.Equal(WinDDecision.Swallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
    }

    [Fact]
    public void WinKeyUpIsNeverSwallowedAndInjectsMenuMaskInstead()
    {
        // Upstream issue #18: swallowing the Win key-up left foreground apps
        // with a stuck Win modifier (Ctrl+C became Win+Ctrl+C, Alt+Tab broke).
        // The Win key-up must always pass through paired with its key-down;
        // a 0xE8 menu mask key suppresses the Start menu instead.
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
        Assert.False(state.LeftWinDown);
        Assert.False(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.PassThrough, Up(state, WinDHook.VkLWin));
    }

    [Fact]
    public void MenuMaskIsTrackedPerWinSide()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkRWin, rightWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, rightWin: true));
        Assert.True(state.RightWinNeedsMask);
        Assert.False(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkRWin));

        // A plain Win key press afterwards needs no mask.
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkRWin, rightWin: true));
        Assert.Equal(WinDDecision.PassThrough, Up(state, WinDHook.VkRWin));
    }

    [Fact]
    public void ReleasingOtherWinKeyDoesNotDisarmStillHeldWinSide()
    {
        // The old single _suppressWinUp flag was cleared by whichever Win
        // key came up first, leaving the still-held side unmasked.
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Down(state, WinDHook.VkRWin, leftWin: true, rightWin: true);
        WinDDecision otherUp = Up(state, WinDHook.VkRWin);
        Assert.NotEqual(WinDDecision.Swallow, otherUp);
        Assert.True(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
    }

    [Fact]
    public void BothWinKeysHeldAtTriggerGetTheirOwnMenuMask()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Down(state, WinDHook.VkRWin, leftWin: true, rightWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow,
            Down(state, WinDHook.VkD, leftWin: true, rightWin: true));
        Assert.True(state.LeftWinNeedsMask);
        Assert.True(state.RightWinNeedsMask);
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkRWin));
        Assert.True(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
    }

    [Fact]
    public void SecondWinPressWhileDStillHeldIsMaskedWithoutRetriggering()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkLWin, leftWin: true));
        Assert.True(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));

        // Releasing D clears the chord so the next Win+D triggers again.
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkLWin, leftWin: true));
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
    }

    [Fact]
    public void DReleasedBeforeWinStillMasksHeldWinKey()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
        Assert.True(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.InjectMenuMask, Up(state, WinDHook.VkLWin));
    }

    [Fact]
    public void PlainDPressAndAutoRepeatPassThrough()
    {
        var state = new WinDHookState();
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkD));
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkD, repeat: true));
        Assert.Equal(WinDDecision.PassThrough, Up(state, WinDHook.VkD));
        Assert.False(state.SwallowDUp);
    }

    [Fact]
    public void StaleRememberedWinStateIsClearedByLiveAsyncState()
    {
        var state = new WinDHookState();
        Down(state, WinDHook.VkLWin, leftWin: true);
        Assert.Equal(WinDDecision.TriggerAndSwallow, Down(state, WinDHook.VkD, leftWin: true));
        // Simulate a missed Win key-up (lock screen / secure desktop): the
        // next physical keydown with no Win held live clears remembered state.
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkX, leftWin: false));
        Assert.False(state.LeftWinDown);
        Assert.False(state.LeftWinNeedsMask);
        Assert.Equal(WinDDecision.Swallow, Up(state, WinDHook.VkD));
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkD, leftWin: false));
    }

    [Fact]
    public void OtherKeysAlwaysPassThrough()
    {
        var state = new WinDHookState();
        Assert.Equal(WinDDecision.PassThrough, Down(state, WinDHook.VkX, leftWin: true));
        Assert.Equal(WinDDecision.PassThrough, Up(state, WinDHook.VkX));
        state.Reset();
        Assert.False(state.LeftWinDown);
        Assert.False(state.RightWinDown);
        Assert.False(state.LeftWinNeedsMask);
        Assert.False(state.RightWinNeedsMask);
        Assert.False(state.DDown);
        Assert.False(state.SwallowDUp);
    }
}

public class WindowClassifierTests
{
    [Fact]
    public void ModalOwnerDisabledByItsDialogIsStillMinimized()
    {
        // Issue #21: a window with an open modal prompt is Disabled.
        // Old classifier returned Hidden for every disabled window.
        var type = WindowClassifier.Classify(
            cloaked: false, disabled: true, visible: true, noActivate: false,
            appWindowStyle: false, toolWindowStyle: false,
            hasVisiblePopup: true, isAltTab: false);
        Assert.Equal(WindowTypeClass.AppWindow, type);
    }

    [Fact]
    public void DisabledWindowWithoutPopupStaysHidden()
    {
        var type = WindowClassifier.Classify(
            cloaked: false, disabled: true, visible: true, noActivate: false,
            appWindowStyle: true, toolWindowStyle: false,
            hasVisiblePopup: false, isAltTab: false);
        Assert.Equal(WindowTypeClass.Hidden, type);
    }

    [Fact]
    public void NormalVisibleAppWindowIsAppWindow()
    {
        var type = WindowClassifier.Classify(
            cloaked: false, disabled: false, visible: true, noActivate: false,
            appWindowStyle: true, toolWindowStyle: false,
            hasVisiblePopup: false, isAltTab: false);
        Assert.Equal(WindowTypeClass.AppWindow, type);
    }

    [Fact]
    public void ShellDesktopWindowsAreAlwaysExcluded()
    {
        Assert.True(WindowClassifier.IsShellWindowClass("Progman"));
        Assert.True(WindowClassifier.IsShellWindowClass("WorkerW"));
        Assert.True(WindowClassifier.IsShellWindowClass("Shell_TrayWnd"));
        Assert.True(WindowClassifier.IsShellWindowClass("Shell_SecondaryTrayWnd"));
        Assert.False(WindowClassifier.IsShellWindowClass("UnrealWindow"));

        var type = WindowClassifier.Classify(
            cloaked: false, disabled: false, visible: true, noActivate: false,
            appWindowStyle: true, toolWindowStyle: false,
            hasVisiblePopup: false, isAltTab: true,
            isShellWindow: true);
        Assert.Equal(WindowTypeClass.Hidden, type);
    }

    [Fact]
    public void BorderlessFullscreenWindowIsStillMinimizedWhenAltTabCheckFails()
    {
        // Valorant / Unreal Engine windowed-fullscreen windows can own helper
        // popups that make IsAltTabWindow return false.
        var type = WindowClassifier.Classify(
            cloaked: false, disabled: false, visible: true, noActivate: false,
            appWindowStyle: false, toolWindowStyle: false,
            hasVisiblePopup: false, isAltTab: false,
            isShellWindow: false, isBorderlessFullscreen: true);
        Assert.Equal(WindowTypeClass.AppWindow, type);
    }
}

public class UpdaterTests
{
    [Fact]
    public void VersionParsingAndComparisonWorkForGitHubTags()
    {
        Assert.Equal(new Version(2, 2, 0), Updater.ParseVersion("v2.2.0"));
        Assert.Equal(new Version(2, 10, 3), Updater.ParseVersion("2.10.3"));
        Assert.Equal(new Version(3, 0, 0), Updater.ParseVersion("v3.0.0-beta.1"));
        Assert.Null(Updater.ParseVersion("not-a-version"));

        Assert.True(Updater.IsNewerVersion(new Version(2, 1, 0), "v2.2.0"));
        Assert.False(Updater.IsNewerVersion(new Version(2, 2, 0), "v2.2.0"));
        Assert.False(Updater.IsNewerVersion(new Version(2, 2, 0), "v2.1.9"));
    }

    [Fact]
    public void OnlyHttpsGitHubUrlsAreAllowed()
    {
        Assert.True(Updater.IsAllowedDownloadUrl("https://github.com/DetectiveLon/ShowDesktopOneMonitor/releases/download/v2.2.0/app.zip"));
        Assert.True(Updater.IsAllowedDownloadUrl("https://objects.githubusercontent.com/abc/file.exe"));
        Assert.True(Updater.IsAllowedDownloadUrl("https://release-assets.githubusercontent.com/abc/file.exe"));
        Assert.False(Updater.IsAllowedDownloadUrl("http://github.com/DetectiveLon/ShowDesktopOneMonitor/releases"));
        Assert.False(Updater.IsAllowedDownloadUrl("https://evil.example.com/app.exe"));
    }

    [Fact]
    public void AssetSelectionMatchesInstalledVsPortableMode()
    {
        var assets = new[]
        {
            new ReleaseAsset("ShowDesktopOneMonitor-Setup-v2.2.0.exe",
                "https://github.com/DetectiveLon/ShowDesktopOneMonitor/releases/download/v2.2.0/ShowDesktopOneMonitor-Setup-v2.2.0.exe", 1000),
            new ReleaseAsset("ShowDesktopOneMonitor-v2.2.0-win-x64.zip",
                "https://github.com/DetectiveLon/ShowDesktopOneMonitor/releases/download/v2.2.0/ShowDesktopOneMonitor-v2.2.0-win-x64.zip", 900),
        };

        Assert.Equal("ShowDesktopOneMonitor-Setup-v2.2.0.exe", Updater.SelectAsset(assets, isInstalled: true)?.Name);
        Assert.Equal("ShowDesktopOneMonitor-v2.2.0-win-x64.zip", Updater.SelectAsset(assets, isInstalled: false)?.Name);
    }
}

public class AdminTaskTests
{
    [Fact]
    public void CreateArgumentsQuotePathWithSpacesAndUseHighestLevel()
    {
        var args = AdminTaskManager.BuildCreateArguments(
            @"C:\Program Files\Show Desktop\ShowDesktopOneMonitor.exe");
        Assert.Contains("\"C:\\Program Files\\Show Desktop\\ShowDesktopOneMonitor.exe\"", args);
        Assert.Contains(AdminTaskManager.TaskName, args);
        Assert.Contains("HIGHEST", args);
        Assert.Contains("ONLOGON", args);
    }

    [Fact]
    public void DeleteArgumentsTargetTheTaskByName()
    {
        var args = AdminTaskManager.BuildDeleteArguments();
        Assert.Contains("/Delete", args);
        Assert.Contains(AdminTaskManager.TaskName, args);
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void DefaultsAreWinShiftDWithoutWinDOverride()
    {
        var settings = AppSettings.Default;
        Assert.False(settings.UseWinDOverride);
        Assert.True(settings.CheckForUpdates);
        Assert.Equal("D", settings.HotkeyKey);
        Assert.Equal((int)(KeyModifiers.Windows | KeyModifiers.Shift), settings.Modifiers);
    }

    [Fact]
    public void CorruptSettingsFileFallsBackToDefaultsInsteadOfCrashing()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(path, "{ this is not json !!!");
        try
        {
            var settings = SettingsStore.LoadFromFile(path);
            Assert.Equal("D", settings.HotkeyKey);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SettingsRoundTripThroughJson()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var settings = new AppSettings
            {
                HotkeyKey = "F9",
                Modifiers = (int)KeyModifiers.Alt,
                UseWinDOverride = false,
                StartWithWindows = true,
            };
            SettingsStore.SaveToFile(settings, path);
            var loaded = SettingsStore.LoadFromFile(path);
            Assert.Equal("F9", loaded.HotkeyKey);
            Assert.Equal((int)KeyModifiers.Alt, loaded.Modifiers);
            Assert.True(loaded.StartWithWindows);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void InvalidHotkeyFallsBackToDefaultKey()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(path, "{\"HotkeyKey\":\"NotARealKey\",\"Modifiers\":999}");
        try
        {
            var settings = SettingsStore.LoadFromFile(path);
            Assert.Equal("D", settings.HotkeyKey);
            Assert.Equal((int)(KeyModifiers.Windows | KeyModifiers.Shift), settings.Modifiers);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
