using LauncherXWinUI.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LauncherXWinUITests
{
    [TestClass]
    public class UserSettingsClassTests
    {
        private static string TestSettingsDir => Path.Combine(Path.GetTempPath(), "LauncherXTest_" + System.Guid.NewGuid().ToString("N"));

        [TestInitialize]
        public void Setup()
        {
            // Point the static settings dir at an isolated temp folder so tests don't touch real data.
            UserSettingsClass.SettingsDir = TestSettingsDir + "\\";
            UserSettingsClass.DataDir = TestSettingsDir + "\\Files";
            UserSettingsClass.BackupDir = TestSettingsDir + "\\Backups";
            Directory.CreateDirectory(UserSettingsClass.SettingsDir);
            Directory.CreateDirectory(UserSettingsClass.DataDir);
        }

        [TestCleanup]
        public void Teardown()
        {
            try { if (Directory.Exists(TestSettingsDir)) Directory.Delete(TestSettingsDir, true); } catch { }
        }

        [TestMethod]
        public void AccentColor_RoundTripsThroughJson()
        {
            // Arrange
            UserSettingsClass.AccentColor = "#EB5757";

            // Act
            UserSettingsClass.WriteSettingsFile();
            UserSettingsClass.AccentColor = "";
            UserSettingsClass.TryReadSettingsFile();

            // Assert
            Assert.AreEqual("#EB5757", UserSettingsClass.AccentColor, "Accent colour should survive a write/read cycle");
        }

        [TestMethod]
        public void GroupColumns_RoundTripsThroughJson()
        {
            UserSettingsClass.GroupColumns = 3;
            UserSettingsClass.WriteSettingsFile();

            UserSettingsClass.GroupColumns = 4; // change before read
            UserSettingsClass.TryReadSettingsFile();

            Assert.AreEqual(3, UserSettingsClass.GroupColumns, "GroupColumns should be restored from file");
        }

        [TestMethod]
        public void GroupColumns_DefaultsTo4WhenMissingOrInvalid()
        {
            // No file exists yet -> default
            UserSettingsClass.GroupColumns = 99;
            UserSettingsClass.TryReadSettingsFile();
            Assert.AreEqual(4, UserSettingsClass.GroupColumns, "Missing file should fall back to 4");
        }

        [TestMethod]
        public void ItemUsage_RecordsAndSortsByRecency()
        {
            // Act
            UserSettingsClass.ItemUsageMap.Clear();
            UserSettingsClass.RecordItemLaunch("C:\\app1.exe");
            System.Threading.Thread.Sleep(20);
            UserSettingsClass.RecordItemLaunch("C:\\app2.exe");
            System.Threading.Thread.Sleep(20);
            UserSettingsClass.RecordItemLaunch("C:\\app1.exe"); // app1 used twice, most recent

            // Assert
            var recent = UserSettingsClass.GetRecentItems();
            Assert.IsTrue(recent.Count >= 2, "Should have at least 2 distinct items");
            Assert.AreEqual("C:\\app1.exe", recent[0].Key, "Most recently used item should be first");
            Assert.AreEqual(2, recent[0].Count, "app1 should have count 2");
        }

        [TestMethod]
        public void ItemUsage_RecordsAndSortsByCount()
        {
            UserSettingsClass.ItemUsageMap.Clear();
            UserSettingsClass.RecordItemLaunch("C:\\rare.exe");
            UserSettingsClass.RecordItemLaunch("C:\\common.exe");
            UserSettingsClass.RecordItemLaunch("C:\\common.exe");
            UserSettingsClass.RecordItemLaunch("C:\\common.exe");

            var mostUsed = UserSettingsClass.GetMostUsedItems();
            Assert.AreEqual("C:\\common.exe", mostUsed[0].Key, "Most-used item should be first");
            Assert.AreEqual(3, mostUsed[0].Count, "common.exe should have count 3");
        }

        [TestMethod]
        public void ItemUsage_PersistsThroughWriteRead()
        {
            UserSettingsClass.ItemUsageMap.Clear();
            UserSettingsClass.RecordItemLaunch("C:\\persisted.exe");
            UserSettingsClass.WriteSettingsFile();

            UserSettingsClass.ItemUsageMap.Clear(); // wipe memory
            UserSettingsClass.TryReadSettingsFile();

            Assert.IsTrue(UserSettingsClass.ItemUsageMap.ContainsKey("C:\\persisted.exe"),
                "ItemUsage should survive a write/read cycle");
        }

        [TestMethod]
        public void GridScale_DefaultsTo1WhenZero()
        {
            UserSettingsClass.GridScale = 0;
            UserSettingsClass.WriteSettingsFile();
            UserSettingsClass.GridScale = 5;
            UserSettingsClass.TryReadSettingsFile();
            Assert.AreEqual(1.0, UserSettingsClass.GridScale, "GridScale of 0 should be coerced to 1");
        }
    }
}
