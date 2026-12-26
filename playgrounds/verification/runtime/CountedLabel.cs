using SimplyLocalize.Components;

public sealed class CountedLabel : LocalizedText
{
    public static int Refreshes;
    public override void Refresh()
    {
        Refreshes++;
        base.Refresh();
    }
}
