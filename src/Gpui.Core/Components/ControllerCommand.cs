namespace Gpui;

internal static class ControllerCommand
{
    // The target may retire between the initial mount check and the native presence check.
    internal static bool Try<TController, TArgument>(
        ViewBase? owner,
        TController controller,
        TArgument argument,
        Action<TController, TArgument> dispatch
    )
        where TController : struct
        where TArgument : allows ref struct
    {
        if (owner?.Runtime.IsMounted != true)
            return false;
        try
        {
            dispatch(controller, argument);
            return true;
        }
        catch (InvalidOperationException error) when (Unavailable(error, owner))
        {
            return false;
        }
    }

    internal static bool Unavailable(InvalidOperationException error, ViewBase? owner) =>
        error is GpuiException native
            ? native.Code == GpuiErrorCode.TargetUnavailable
            : owner?.Runtime.IsMounted != true;
}
