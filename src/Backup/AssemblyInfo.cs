using System.Runtime.CompilerServices;

// Allow tests and the UI to use the internal restore planning and recovery types.
[assembly: InternalsVisibleTo("Backup.Tests")]
[assembly: InternalsVisibleTo("Brave.Tests")]
[assembly: InternalsVisibleTo("Linux.Tests")]
[assembly: InternalsVisibleTo("UI")]
[assembly: InternalsVisibleTo("UI.Tests")]
