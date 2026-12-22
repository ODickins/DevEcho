using System.Net;

namespace DevEcho.Testing;

/// <summary>DevEcho couldn't be reached, or refused a request.</summary>
public class DevEchoException : Exception
{
    /// <summary>Creates the exception.</summary>
    public DevEchoException(string message, HttpStatusCode? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>What DevEcho answered, or null when there was no answer.</summary>
    public HttpStatusCode? StatusCode { get; }
}

/// <summary>
/// A check failed: a call, request, email or message wasn't what the test expected. The message says what was
/// expected and what DevEcho saw instead. Any test framework reports it as a failed test.
/// </summary>
public sealed class DevEchoVerificationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public DevEchoVerificationException(string message)
        : base(message)
    {
    }
}
