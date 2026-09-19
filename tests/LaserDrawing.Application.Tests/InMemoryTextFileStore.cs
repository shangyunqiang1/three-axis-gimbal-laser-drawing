using System.IO;
using LaserDrawing.Application;

namespace LaserDrawing.Application.Tests;

/// <summary>In-memory file-store port. The absolute path must match what the store under test resolves,
/// so construct it with the same value that is passed to the store.</summary>
internal sealed class InMemoryTextFileStore(string path, string contents) : ITextFileStore
{
    public string Contents { get; private set; } = contents;
    public bool Exists(string candidate) => candidate == path;
    public string ReadAllText(string candidate) => candidate == path ? Contents : throw new FileNotFoundException();
    public void WriteAllTextAtomically(string candidate, string updated) => Contents = candidate == path
        ? updated
        : throw new FileNotFoundException();
}
