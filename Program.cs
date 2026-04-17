namespace WhisperTranscriber;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(StartupArgs.Parse(args)));
    }
}
