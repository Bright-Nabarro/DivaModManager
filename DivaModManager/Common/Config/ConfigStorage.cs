using DivaModManager.Common.Helpers;
using DivaModManager.Features.Debug;
using System;
using System.IO;

namespace DivaModManager.Common.Config
{
    internal static class ConfigStorage
    {
        public static readonly string DirectoryPath = Path.Combine(Global.assemblyLocation, "config");

        public static string GetPath(string fileName)
        {
            return Path.Combine(DirectoryPath, fileName);
        }

        public static bool EnsureDirectory()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                return true;
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"Failed to create config directory '{DirectoryPath}': {ex.Message}", LoggerType.Error);
                return false;
            }
        }
    }
}
