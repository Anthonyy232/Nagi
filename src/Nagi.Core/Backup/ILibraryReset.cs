namespace Nagi.Core.Backup;

public interface ILibraryReset
{
    Task ClearAllLibraryDataAsync();

    Task RunWhileQuietAsync(string reason, Func<Task> action);
}
