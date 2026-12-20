namespace Mozg.Core;

public sealed class BrainDecision
{
    public string Say { get; set; } = "";
    public bool Done { get; set; }
    public BrainAction? Action { get; set; }
}

public sealed class BrainAction
{
    public string Type { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public string Text { get; set; } = "";
    public string Combo { get; set; } = "";
    public string Direction { get; set; } = "";
    public int Steps { get; set; } = 1;
    public string Target { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public int Milliseconds { get; set; } = 700;
}
