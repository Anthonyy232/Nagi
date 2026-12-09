namespace Nagi.Presentation.Shell;

public interface IApplicationLifecycle
{
    bool IsShowingOnboarding { get; }

    void ShowMainShell();

    void ShowOnboarding();

    void Restart();
}
