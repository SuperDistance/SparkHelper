using SparkHelper.Core.Service;
using Xunit;

namespace SparkHelper.Tests;

public class TuningHelperTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void UninstallPreservesFilesOutsideTheHelper(bool portableApp, bool unrelatedFile)
    {
        var directory = Directory.CreateTempSubdirectory("SparkHelper-uninstall-").FullName;
        try
        {
            string cli = Path.Combine(directory, "spark.exe");
            string app = Path.Combine(directory, "SparkHelper.exe");
            string notes = Path.Combine(directory, "notes.txt");
            File.WriteAllText(cli, "CLI");
            if (portableApp) File.WriteAllText(app, "tray app");
            if (unrelatedFile) File.WriteAllText(notes, "user notes");

            TuningHelper.RemoveHelperFiles(directory);

            Assert.Equal(portableApp, File.Exists(cli));
            Assert.Equal(portableApp, File.Exists(app));
            Assert.Equal(unrelatedFile, File.Exists(notes));
            Assert.Equal(portableApp || unrelatedFile, Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
