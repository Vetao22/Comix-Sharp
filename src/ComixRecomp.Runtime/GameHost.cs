namespace ComixRecomp.Runtime;

public static partial class GameHost
{
    /// <summary>Runs the game window on the calling thread until the player quits. Returns the exit code.</summary>
    public static int Run(GameLaunchOptions options) => RunImpl(options);
}
