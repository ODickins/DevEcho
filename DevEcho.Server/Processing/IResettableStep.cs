namespace DevEcho.Server.Processing;

/// <summary>
/// A processor that remembers something in memory between requests, such as how far a sequence has got.
/// <c>POST {admin}/api/steps/reset</c> clears it, so an automated test can start from a clean slate without restarting us.
/// </summary>
public interface IResettableStep
{
    void Reset();
}
