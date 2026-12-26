namespace OpenCommonwealth.Services;

public static class IndexWrap
{
    public static int Wrap(int i, int n) => ((i % n) + n) % n;
}
