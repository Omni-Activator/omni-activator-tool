namespace VeronicaUnlocker;

internal static class SequenceDiagnostics
{
    public static string Stage { get; private set; } = "Not started";
    public static string LastError { get; private set; } = "";

    public static void Reset()
    {
        LastError = "";
        SetStage("Reading device version");
    }

    public static void SetStage(string stage)
    {
        Stage = stage;
        Write("STAGE " + stage);
    }

    public static bool Fail(string message)
    {
        LastError = Stage + ": " + message;
        Write("FAILED " + LastError);
        return false;
    }

    public static bool Fail(Exception error) => Fail(error.GetType().Name + ": " + error.Message);

    public static void Write(string message)
    {
        try
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "sequence.log"),
                DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine);
        }
        catch { }
    }
}
