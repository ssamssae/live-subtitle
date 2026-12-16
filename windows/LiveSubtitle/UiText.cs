using System.Globalization;

namespace LiveSubtitle;

internal static class UiText
{
    public static bool Korean { get; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ko", StringComparison.OrdinalIgnoreCase);

    public static string T(string ko, string en) => Korean ? ko : en;

    public static string Title => T("실시간 자막", "Live Subtitles");
    public static string PressStart => T("▶ 를 누르면 시작해요.", "Press ▶ to start.");
    public static string Preparing => T("준비 중이에요.", "Getting ready.");
    public static string ListeningPc => T("듣는 중이에요. PC 소리", "Listening. PC audio");
    public static string ListeningMic => T("듣는 중이에요. 마이크", "Listening. Microphone");
    public static string Stopped => T("멈췄어요. ▶ 를 누르면 다시 시작해요.", "Stopped. Press ▶ to start again.");
    public static string QuietPc => T("소리가 안 들어와요. 재생 중인지 확인해 주세요.", "No audio is coming in. Check that something is playing.");
    public static string QuietMic => T("마이크에 소리가 안 들어와요.", "No audio is coming in from the microphone.");
    public static string FailModel => T("모델을 받지 못했어요. ▶ 를 누르면 다시 시도해요.", "Could not download the model. Press ▶ to try again.");
    public static string FailMic => T("마이크를 찾지 못했어요.", "No microphone was found.");
    public static string FailAudio => T("소리를 열지 못했어요.", "Could not open the audio device.");
    public static string FailFile => T("음성 파일을 열지 못했어요.", "Could not open the audio file.");
    public static string FailGeneric => T("시작하지 못했어요.", "Could not start.");
    public static string Pc => T("PC 소리", "PC audio");
    public static string Mic => T("마이크", "Mic");
    public static string Smaller => T("가-", "A-");
    public static string Larger => T("가+", "A+");
    public static string TipStart => T("시작", "Start");
    public static string TipStop => T("멈춤", "Stop");
    public static string TipSmaller => T("글자 작게", "Smaller text");
    public static string TipLarger => T("글자 크게", "Larger text");
    public static string TipClose => T("끝내기", "Close");

    public static string Download(string labelKo, string labelEn, string got, string total) =>
        T($"모델 받는 중이에요. {labelKo} {got} / {total}", $"Downloading the {labelEn} model. {got} / {total}");
}
