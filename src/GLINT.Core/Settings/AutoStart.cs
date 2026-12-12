namespace GLINT.Core.Settings;

/// <summary>Whether GLINT launches (quietly, without its main window) when the user signs in.</summary>
public interface IAutoStart
{
    /// <summary>Command-line flag passed on sign-in launches.</summary>
    const string BackgroundArgument = "--background";

    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}
