namespace HotChocolate.SemanticSearch;

internal static class SearchCursor
{
    public static string Encode(int offset)
        => Convert.ToBase64String(BitConverter.GetBytes(offset));

    public static int Decode(string? cursor, int resultCount)
    {
        if (cursor is null)
        {
            return 0;
        }

        int offset;

        try
        {
            var bytes = Convert.FromBase64String(cursor);

            if (bytes.Length < 4)
            {
                throw new InvalidSearchCursorException();
            }

            offset = BitConverter.ToInt32(bytes, 0);
        }
        catch (FormatException)
        {
            throw new InvalidSearchCursorException();
        }

        if (offset < 0 || offset > resultCount)
        {
            throw new InvalidSearchCursorException();
        }

        return offset;
    }
}
