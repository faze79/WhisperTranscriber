namespace WhisperTranscriber;

public record StartupArgs(
    string? AudioPath,
    string? Model,
    string? Language,
    bool AutoStart,
    string? OutputPath,
    bool QuitOnComplete,
    string? InitialPrompt,
    bool Diarize,
    bool? IncludeTimestamps)
{
    public static StartupArgs Parse(string[] args)
    {
        string? audio = null, model = null, language = null, output = null, prompt = null;
        bool autoStart = false, quit = false, diarize = false;
        bool? includeTs = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "-m" or "--model" when i + 1 < args.Length:
                    model = args[++i];
                    break;
                case "-l" or "--language" when i + 1 < args.Length:
                    language = args[++i];
                    break;
                case "-o" or "--output" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "-s" or "--start":
                    autoStart = true;
                    break;
                case "-q" or "--quit":
                    quit = true;
                    break;
                case "-p" or "--prompt" when i + 1 < args.Length:
                    prompt = args[++i];
                    break;
                case "-d" or "--diarize":
                    diarize = true;
                    break;
                case "--no-timestamps" or "--plain":
                    includeTs = false;
                    break;
                case "--timestamps":
                    includeTs = true;
                    break;
                case "-h" or "--help" or "/?":
                    ShowHelp();
                    Environment.Exit(0);
                    break;
                default:
                    if (audio is null && !a.StartsWith('-'))
                        audio = a;
                    break;
            }
        }

        // --output implica --start; --quit implica --start
        if (output is not null || quit) autoStart = true;

        return new StartupArgs(audio, model, language, autoStart, output, quit, prompt, diarize, includeTs);
    }

    private static void ShowHelp()
    {
        MessageBox.Show(
            "WhisperTranscriber [audio-file] [opzioni]\n\n" +
            "Opzioni:\n" +
            "  -m, --model <nome>      Modello (large-v3-turbo, large-v3, medium, small, ...) o repo HuggingFace\n" +
            "  -l, --language <codice> Lingua audio (it, en, auto, ...)\n" +
            "  -o, --output <path>     Salva il risultato nel file indicato (.txt o .srt)\n" +
            "  -p, --prompt <testo>    Prompt iniziale (vocabolario di contesto)\n" +
            "  -d, --diarize           Identifica speaker (richiede token HuggingFace)\n" +
            "      --no-timestamps     Output senza timestamp (--plain alias)\n" +
            "      --timestamps        Forza inclusione timestamp\n" +
            "  -s, --start             Avvia automaticamente la trascrizione\n" +
            "  -q, --quit              Chiude l'app al termine (implica --start); exit code 1 se fallisce\n" +
            "  -h, --help              Mostra questo aiuto\n\n" +
            "Esempi:\n" +
            "  WhisperTranscriber.exe \"audio.aac\" -m large-v3-turbo -l it -s\n" +
            "  WhisperTranscriber.exe \"audio.aac\" -m tiny -o \"out.txt\" -q\n" +
            "  WhisperTranscriber.exe \"audio.aac\" -p \"polizza, franchigia\" -d -q",
            "Whisper Transcriber - Aiuto",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
