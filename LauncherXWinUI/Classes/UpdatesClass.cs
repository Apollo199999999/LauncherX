using Octokit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Class that handles checking for updates
    /// </summary>
    public static class UpdatesClass
    {
        /// <summary>
        /// Use Win32 API to check whether an internet connection exists
        /// </summary>
        /// <returns></returns>
        private static bool CheckForInternetConnection()
        {
            int Desc;
            return Shell32.InternetGetConnectedState(out Desc, 0);
        }

        /// <summary>
        /// Asynchronous method that checks whether there's a new version of LauncherX available by checking GitHub and updates an internal variable
        /// </summary>
        /// <returns>Boolean stating whether there is an update or not, or null if it failed to check for updates</returns>
        public async static Task<bool?> IsUpdateAvailable()
        {
            // DISABLED: the GitHub/network call crashes startup in offline/sandboxed environments.
            // Returning null means "unknown" and the caller treats it as "no update". (User: app crashed on load.)
            return null;

            /*
            try
            {
                if (CheckForInternetConnection() != true)
                {
                    return null;
                }

                GitHubClient client = new GitHubClient(new ProductHeaderValue("LauncherX"));
                Task<IReadOnlyList<Release>> getReleases =
                    client.Repository.Release.GetAll("Apollo199999999", "LauncherX");
                if (await Task.WhenAny(getReleases, Task.Delay(8000)) != getReleases)
                {
                    return null;
                }

                IReadOnlyList<Release> releases = getReleases.Result;

                if (releases.Count <= 0)
                {
                    return false;
                }

                string latestReleaseTag = releases[0].TagName;
                if (latestReleaseTag.StartsWith("v"))
                {
                    latestReleaseTag = latestReleaseTag.Substring(1, latestReleaseTag.Length - 1);
                }

                string installedVersionString = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                installedVersionString = installedVersionString.Substring(0, installedVersionString.Length - 2);

                Version latestGitHubRelease = new Version(latestReleaseTag);
                Version localInstalledVersion = new Version(installedVersionString);
                int versionComparison = localInstalledVersion.CompareTo(latestGitHubRelease);

                if (versionComparison < 0)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch
            {
                return null;
            }
            */
        }
    }
}
