namespace NexMed360.Application.Fhir;

// These are application limits, shared by incoming searches and outgoing history reads.
public static class FhirPagingRules
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 30;
    public const int MaxOffset = 10000;
    public const int MaxHistoryPages = 20;
    public const int MaxResults = 500;
    public const string InvalidPageMessage = "Choose a page size from 1 to 30 and an offset from 0 to 10000.";

    public static bool IsValidPage(int offset, int count)
    {
        return offset >= 0 && offset <= MaxOffset && count >= 1 && count <= MaxPageSize;
    }

    public static bool IsValidNextOffset(int nextOffset, int currentOffset, int count)
    {
        return IsValidPage(nextOffset, count) && nextOffset == currentOffset + count;
    }
}
