using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BawsaqOffline.Core.Engine;
using BawsaqOffline.Core.Models;
using BawsaqOffline.Core.Persistence;
using BawsaqOffline.Core.Trading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BawsaqOffline.Core.Tests
{
    [TestClass]
    public sealed class SaveManagerTests
    {
        private string tempDir;

        [TestInitialize]
        public void SetUp()
        {
            tempDir = Path.Combine(
                Path.GetTempPath(),
                "bawsaq-core-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TestCleanup]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        [TestMethod]
        public void Load_ReturnsFalseWhenSaveFileDoesNotExist()
        {
            string savePath = Path.Combine(tempDir, "missing.json");
            var manager = new SaveManager(savePath);
            var market = new MarketEngine(seed: 11);
            var portfolio = new Portfolio();

            Assert.IsFalse(manager.Load(market, portfolio));
        }

        [TestMethod]
        public void SaveAndLoad_RoundTripsPricesHistoryHoldingsClockAndActiveEvents()
        {
            string savePath = Path.Combine(tempDir, "nested", "save.json");
            var manager = new SaveManager(savePath);

            var sourceMarket = new MarketEngine(seed: 77);
            var sourcePortfolio = new Portfolio();

            DateTime t0 = new DateTime(2026, 11, 26, 14, 0, 0, DateTimeKind.Utc);
            sourceMarket.RestoreClock(t0);
            sourceMarket.ProcessElapsedTime(t0.AddMinutes(3)); // 6 ticks

            var activeEvent = new MarketEvent(
                "lester.test.bet",
                "Test Event",
                "Persisted active event",
                new List<string> { "BET" },
                15m,
                0.01m,
                10);
            sourceMarket.StartEvent(activeEvent);
            sourceMarket.Tick(t0.AddMinutes(4));

            sourcePortfolio.Buy(sourceMarket.GetStock("BET"), 12);
            sourcePortfolio.Buy(sourceMarket.GetStock("VAP"), 5);

            Stock betSrc = sourceMarket.GetStock("BET");
            decimal expectedBetPrice = betSrc.Price;
            decimal expectedBetPrev = betSrc.PreviousPrice;
            int expectedBetHistoryCount = betSrc.PriceHistory.Count;
            DateTime expectedClock = sourceMarket.LastMarketUpdate;

            manager.Save(sourceMarket, sourcePortfolio);
            Assert.IsTrue(File.Exists(savePath));

            var loadedMarket = new MarketEngine(seed: 999);
            var loadedPortfolio = new Portfolio();
            Assert.IsTrue(manager.Load(loadedMarket, loadedPortfolio));

            Stock betLoaded = loadedMarket.GetStock("BET");
            Assert.AreEqual(expectedBetPrice, betLoaded.Price);
            Assert.AreEqual(expectedBetPrev, betLoaded.PreviousPrice);
            Assert.AreEqual(expectedBetHistoryCount, betLoaded.PriceHistory.Count);
            Assert.AreEqual(
                betSrc.PriceHistory.Select(p => p.Price).ToArray().Length,
                betLoaded.PriceHistory.Select(p => p.Price).ToArray().Length);
            for (int i = 0; i < expectedBetHistoryCount; i++)
            {
                Assert.AreEqual(betSrc.PriceHistory[i].Price, betLoaded.PriceHistory[i].Price);
                Assert.AreEqual(betSrc.PriceHistory[i].Timestamp, betLoaded.PriceHistory[i].Timestamp);
            }

            Assert.AreEqual(12L, loadedPortfolio.GetShares("BET"));
            Assert.AreEqual(5L, loadedPortfolio.GetShares("VAP"));
            Assert.AreEqual(expectedClock, loadedMarket.LastMarketUpdate);

            List<MarketEvent> restoredEvents = loadedMarket.GetActiveEvents().ToList();
            Assert.AreEqual(1, restoredEvents.Count);
            Assert.AreEqual("lester.test.bet", restoredEvents[0].Id);
            Assert.AreEqual(9, restoredEvents[0].RemainingTicks);
            // Load must NOT re-apply instant PriceImpactPercent.
            Assert.AreEqual(expectedBetPrice, betLoaded.Price);
        }

        [TestMethod]
        public void SecondSave_CreatesBackupAndReplacesPrimaryFileCleanly()
        {
            string savePath = Path.Combine(tempDir, "save.json");
            var manager = new SaveManager(savePath);
            var market = new MarketEngine(seed: 3);
            var portfolio = new Portfolio();

            manager.Save(market, portfolio);
            Assert.IsTrue(File.Exists(savePath));
            Assert.IsFalse(File.Exists(savePath + ".bak"));
            Assert.IsFalse(File.Exists(savePath + ".tmp"));

            portfolio.Buy(market.GetStock("FRT"), 8);
            manager.Save(market, portfolio);

            Assert.IsTrue(File.Exists(savePath));
            Assert.IsTrue(File.Exists(savePath + ".bak"));
            Assert.IsFalse(File.Exists(savePath + ".tmp"));
        }
    }
}
