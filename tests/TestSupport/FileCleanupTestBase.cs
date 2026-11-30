// Re-creates dotnet/runtime's FileCleanupTestBase (src/libraries/Common/tests/TestUtilities/System/IO) as far as the
// stream conformance suite uses it: a base class with an owned temporary test directory and a Dispose(bool) to override.
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace System.IO;

public abstract class FileCleanupTestBase : IDisposable
{
    protected FileCleanupTestBase()
    {
        TestDirectory = Path.Combine(
            Path.GetTempPath(),
            "#" + GetType().Name + "_" + Path.GetRandomFileName()
        );
        Directory.CreateDirectory(TestDirectory);
    }

    ~FileCleanupTestBase() => Dispose(false);

    protected string TestDirectory { get; }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (Directory.Exists(TestDirectory))
        {
            Directory.Delete(TestDirectory, recursive: true);
        }
    }
}
