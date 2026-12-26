namespace FieldDesk.Api.Features.Agent;

/// <summary>The system prompt from AgentPrompt.md. Increase the version in its first line with every change.</summary>
public static class AgentPrompt
{
    static AgentPrompt()
    {
        using var stream = typeof(AgentPrompt).Assembly.GetManifestResourceStream("AgentPrompt.md")!;
        using var reader = new StreamReader(stream);
        Version = reader.ReadLine()!.Replace("version:", "").Trim();
        Text = reader.ReadToEnd().Trim();
    }

    public static string Version { get; }
    public static string Text { get; }
}
