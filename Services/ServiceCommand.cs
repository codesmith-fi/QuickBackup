using System;
using System.IO;
using System.Reflection;

namespace QuickBackup.Services;

internal static class ServiceCommand
{
    /// <summary>The program and arguments that start this application as the daemon.</summary>
    public static string[] Daemon()
    {
        string program = Environment.ProcessPath
            ?? throw new InvalidOperationException("The location of the QuickBackup program could not be determined.");

        // Started as "dotnet QuickBackup.dll": the service needs the library too
        if (Path.GetFileNameWithoutExtension(program) == "dotnet")
        {
            string library = Path.Combine(AppContext.BaseDirectory, Assembly.GetExecutingAssembly().GetName().Name + ".dll");
            return new[] { program, library, "--daemon" };
        }

        return new[] { program, "--daemon" };
    }
}
