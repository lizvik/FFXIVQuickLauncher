using System.Threading;
using System.Threading.Tasks;

namespace XIVLauncher.Common.Patching;

public interface IRepairFileOperations
{
    Task MoveFile(string sourceFile, string targetFile, CancellationToken cancellationToken = default);
    Task CreateDirectory(string dir, CancellationToken cancellationToken = default);
    Task RemoveDirectory(string dir, bool recursive = false, CancellationToken cancellationToken = default);
}
