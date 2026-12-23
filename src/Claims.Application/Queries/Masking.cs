namespace Claims.Application.Queries;

public static class Masking
{
    /// <summary>Keeps the last four characters, for example ************1234.</summary>
    public static string AccountNumber(string value) =>
        value.Length <= 4 ? new string('*', value.Length) : new string('*', value.Length - 4) + value[^4..];
}
