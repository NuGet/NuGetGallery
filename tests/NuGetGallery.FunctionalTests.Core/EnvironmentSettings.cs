// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.IO;
using System.Linq;

namespace NuGetGallery.FunctionalTests
{
    /// <summary>
    /// This class reads the various test run settings which are set through env variable.
    /// </summary>
    public static class EnvironmentSettings
    {
        private static EnvironmentVariableTarget[] Targets = new[]
        {
            EnvironmentVariableTarget.Process,
            EnvironmentVariableTarget.User,
            EnvironmentVariableTarget.Machine
        };

        public const string ConfigurationFilePathVariableName = "ConfigurationFilePath";

        internal static bool IsCloudTestWorker => Environment.GetEnvironmentVariable("CloudTestWorkerCustomVstestExe") != null;

        internal static bool IsReadOnlyMode => bool.Parse(Environment.GetEnvironmentVariable("NuGetGalleryReadOnlyMode") ?? bool.FalseString);

        public static string ConfigurationFilePath
        {
            get
            {
                var discoverySettings = AppContext.GetData("NuGetGallery.FunctionalTests.AspireDiscoverySettings") as string;
                if (!string.IsNullOrEmpty(discoverySettings) && !IsCloudTestWorker)
                {
                    return GetEnvironmentVariable(ConfigurationFilePathVariableName, required: false)
                        ?? Path.Combine(AppContext.BaseDirectory, discoverySettings);
                }

#if DEBUG
                bool required = false;
#else
                bool required = true;
#endif
                return GetEnvironmentVariable(ConfigurationFilePathVariableName, required)
                    ?? Path.Combine(GetRepositoryRoot(Directory.GetCurrentDirectory()), "tests/NuGetGallery.FunctionalTests/settings.DEV.json");
            }
        }

        private static string GetRepositoryRoot(string startingDirectory)
        {
            var current = new DirectoryInfo(startingDirectory);

            while (current != null && !current.GetFiles("NuGetGallery.FunctionalTests.sln").Any())
            {
                current = current.Parent;
            }

            if (current == null)
            {
                throw new InvalidOperationException("Could not find the repository root.");
            }

            return current.FullName;
        }

        private static string GetEnvironmentVariable(string key, bool required)
        {
            var output = Targets
                .Select(target => Environment.GetEnvironmentVariable(key, target))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .FirstOrDefault();

            if (required && output == null)
            {
                throw new ArgumentException($"The environment variable '{key}' is not defined.");
            }

            return output;
        }
    }
}
