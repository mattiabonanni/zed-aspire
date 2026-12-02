namespace AspireDebugHelper;

/// <summary>An error whose message is shown to the user as is.</summary>
sealed class HelperException(string message) : Exception(message);
