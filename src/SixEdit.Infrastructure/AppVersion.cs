namespace SixEdit.Infrastructure;

// Directory.Build.props sets the version for every 6edit assembly.
public static class AppVersion
{
    public static string Current { get; } = typeof(AppVersion).Assembly.GetName().Version!.ToString(3);
    public static string UserAgent => "6edit/" + Current;
}
