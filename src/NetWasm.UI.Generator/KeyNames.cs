using System.Collections.Generic;

namespace NetWasm.UI.Generator;

/// <summary>
/// The names a key has in <c>KeyboardEvent.key</c> (W3C "UI Events KeyboardEvent key Values"), for the list of
/// <c>@onkeydown:keys</c>. A key that types a character is that character.
/// </summary>
internal static class KeyNames
{
    private static readonly HashSet<string> Names = new(System.StringComparer.Ordinal);

    // Any case → the name.
    private static readonly Dictionary<string, string> Similar = new(System.StringComparer.OrdinalIgnoreCase)
    {
        // What other libraries, old browsers and keyboards call them.
        ["Esc"] = "Escape", ["Spacebar"] = "Space", ["Del"] = "Delete", ["Ins"] = "Insert", ["Return"] = "Enter",
        ["Up"] = "ArrowUp", ["Down"] = "ArrowDown", ["Left"] = "ArrowLeft", ["Right"] = "ArrowRight",
        ["PgUp"] = "PageUp", ["PgDn"] = "PageDown", ["Ctrl"] = "Control", ["Cmd"] = "Meta", ["Command"] = "Meta",
        ["Win"] = "Meta", ["OS"] = "Meta", ["Option"] = "Alt", ["AltGr"] = "AltGraph", ["Apps"] = "ContextMenu",
    };

    static KeyNames()
    {
        const string names = "Space Unidentified Alt AltGraph CapsLock Control Fn FnLock Meta NumLock ScrollLock Shift Symbol SymbolLock Hyper Super "
            + "Enter Tab ArrowDown ArrowLeft ArrowRight ArrowUp End Home PageDown PageUp "
            + "Backspace Clear Copy CrSel Cut Delete EraseEof ExSel Insert Paste Redo Undo "
            + "Accept Again Attn Cancel ContextMenu Escape Execute Find Help Pause Play Props Select ZoomIn ZoomOut "
            + "BrightnessDown BrightnessUp Eject LogOff Power PowerOff PrintScreen Hibernate Standby WakeUp "
            + "AllCandidates Alphanumeric CodeInput Compose Convert Dead FinalMode GroupFirst GroupLast GroupNext GroupPrevious ModeChange NextCandidate NonConvert PreviousCandidate Process SingleCandidate "
            + "HangulMode HanjaMode JunjaMode Eisu Hankaku Hiragana HiraganaKatakana KanaMode KanjiMode Katakana Romaji Zenkaku ZenkakuHankaku "
            + "Soft1 Soft2 Soft3 Soft4 ChannelDown ChannelUp Close MailForward MailReply MailSend MediaClose MediaFastForward MediaPause MediaPlay MediaPlayPause MediaRecord MediaRewind MediaStop MediaTrackNext MediaTrackPrevious New Open Print Save SpellCheck "
            + "Key11 Key12 AudioBalanceLeft AudioBalanceRight AudioBassBoostDown AudioBassBoostToggle AudioBassBoostUp AudioFaderFront AudioFaderRear AudioSurroundModeNext AudioTrebleDown AudioTrebleUp AudioVolumeDown AudioVolumeUp AudioVolumeMute "
            + "MicrophoneToggle MicrophoneVolumeDown MicrophoneVolumeUp MicrophoneVolumeMute SpeechCorrectionList SpeechInputToggle "
            + "LaunchApplication1 LaunchApplication2 LaunchCalendar LaunchContacts LaunchMail LaunchMediaPlayer LaunchMusicPlayer LaunchPhone LaunchScreenSaver LaunchSpreadsheet LaunchWebBrowser LaunchWebCam LaunchWordProcessor "
            + "BrowserBack BrowserFavorites BrowserForward BrowserHome BrowserRefresh BrowserSearch BrowserStop "
            + "AppSwitch Call Camera CameraFocus EndCall GoBack GoHome HeadsetHook LastNumberRedial Notification MannerMode VoiceDial "
            + "TV TV3DMode TVAntennaCable TVAudioDescription TVAudioDescriptionMixDown TVAudioDescriptionMixUp TVContentsMenu TVDataService TVInput TVInputComponent1 TVInputComponent2 TVInputComposite1 TVInputComposite2 TVInputHDMI1 TVInputHDMI2 TVInputHDMI3 TVInputHDMI4 TVInputVGA1 TVMediaContext TVNetwork TVNumberEntry TVPower TVRadioService TVSatellite TVSatelliteBS TVSatelliteCS TVSatelliteToggle TVTerrestrialAnalog TVTerrestrialDigital TVTimer "
            + "AVRInput AVRPower ColorF0Red ColorF1Green ColorF2Yellow ColorF3Blue ColorF4Grey ColorF5Brown ClosedCaptionToggle Dimmer DisplaySwap DVR Exit FavoriteClear0 FavoriteClear1 FavoriteClear2 FavoriteClear3 FavoriteRecall0 FavoriteRecall1 FavoriteRecall2 FavoriteRecall3 FavoriteStore0 FavoriteStore1 FavoriteStore2 FavoriteStore3 "
            + "Guide GuideNextDay GuidePreviousDay Info InstantReplay Link ListProgram LiveContent Lock MediaApps MediaAudioTrack MediaLast MediaSkipBackward MediaSkipForward MediaStepBackward MediaStepForward MediaTopMenu NavigateIn NavigateNext NavigateOut NavigatePrevious NextFavoriteChannel NextUserProfile OnDemand Pairing PinPDown PinPMove PinPToggle PinPUp PlaySpeedDown PlaySpeedReset PlaySpeedUp RandomToggle RcLowBattery RecordSpeedNext RfBypass ScanChannelsToggle ScreenModeNext Settings SplitScreenToggle STBInput STBPower Subtitle Teletext VideoModeNext Wink ZoomToggle";
        foreach (var name in names.Split(' '))
        {
            Add(name);
        }

        for (var i = 1; i <= 24; i++)
        {
            Add("F" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        static void Add(string name)
        {
            Names.Add(name);
            Similar[name] = name;
        }
    }

    /// <summary>Whether a key can have this name: a known one, or one character (two UTF-16 units outside the basic plane).</summary>
    public static bool IsKey(string name) =>
        name.Length == 1 || (name.Length == 2 && char.IsSurrogatePair(name[0], name[1])) || Names.Contains(name);

    /// <summary>The key probably meant by a name no key has: another case, another library's name, or <c>Keys.Enter</c>.</summary>
    public static string? Closest(string name)
    {
        const string type = "Keys.";
        return Similar.TryGetValue(name.StartsWith(type, System.StringComparison.Ordinal) ? name.Substring(type.Length) : name, out var known) ? known : null;
    }
}
