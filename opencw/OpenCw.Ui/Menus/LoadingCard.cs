namespace OpenCommonwealth;

public interface ILoadingCard
{
    string Text { set; }
    bool TextVisible { set; }
    float ShadeAlpha { set; }
    bool Visible { set; }
}

public static class LoadingCardMessage
{
    public static void Show(ILoadingCard card, string text)
    {
        card.ShadeAlpha = 1f;
        card.TextVisible = true;
        card.Text = text;
        card.Visible = true;
    }
}
