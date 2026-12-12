using System.Runtime.CompilerServices;
using MatDrive.Localization;

namespace MatDrive.Tests;

/// <summary>The tests read the texts as the standalone MatDrive does: the product's catalog and the shell's (its Program adds them at the start).</summary>
internal static class Setup
{
    [ModuleInitializer]
    internal static void Texts() => TextCatalog.AddAssembly(typeof(Program).Assembly);
}
