using Avalonia;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using SourceGit.Native;

[assembly: AvaloniaTestApplication(typeof(SourceGit.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SourceGit.Tests;

public static class TestAppBuilder
{
    static TestAppBuilder()
    {
        var root = Path.Combine(Path.GetTempPath(), "sourcegit-headless-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        if (!OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "config"));
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(root, "cache"));
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "data"));
        }

        OS.SetupBasicDirectories();
        TestRepo.EnsureGitExecutable();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<SourceGit.App>();
        builder.UseHeadless(new AvaloniaHeadlessPlatformOptions()
        {
            UseHeadlessDrawing = false,
        });
        builder.UseSkia();
        builder.WithInterFont();
        builder.With(new FontManagerOptions()
        {
            DefaultFamilyName = "fonts:Inter#Inter"
        });
        builder.ConfigureFonts(manager =>
        {
            var monospace = new EmbeddedFontCollection(
                new Uri("fonts:SourceGit", UriKind.Absolute),
                new Uri("avares://SourceGit/Resources/Fonts", UriKind.Absolute));
            manager.AddFontCollection(monospace);
        });

        return builder;
    }
}
