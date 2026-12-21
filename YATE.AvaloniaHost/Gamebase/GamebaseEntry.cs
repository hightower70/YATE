namespace YATE.AvaloniaHost.Gamebase;

public sealed record GamebaseEntry(
    string Difficulty,
    string Publisher,
    string Name,
    string Comment,
    string MemoText,
    string Genre,
    string Language,
    string Year,
    string Programmer,
    string ScreenshotFileName,
    string GameFileName,
    string ScreenshotPath,
    string GamePath);
