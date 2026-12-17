using System.Runtime.InteropServices;

// P/Invokes in this assembly search System32 only, never the application folder, the current folder or PATH.
// Every library they name lives in System32. Main also registers SystemLibraries, which loads them from System32 by
// full path: the host's own native search folders (the application folder, for a self-contained app) are probed
// before this attribute is consulted. It covers this assembly only: the .NET runtime, WinForms and WPF keep their own rules.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
