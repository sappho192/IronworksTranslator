using System.IO;

namespace IronworksTranslator.Tests.TestSupport;

internal sealed class TempDirectoryScope : IDisposable
{
    public TempDirectoryScope(string prefix = "IronworksTranslator.Tests")
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"{prefix}.{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string FilePath(string fileName) => System.IO.Path.Combine(Path, fileName);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
