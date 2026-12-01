using System;
using System.Collections.Generic;
using System.Linq;
using BawsaqOffline.Core.Catalog;
using BawsaqOffline.Core.Engine;
using BawsaqOffline.Core.Events;
using BawsaqOffline.Core.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BawsaqOffline.Core.Tests
{
    [TestClass]
    public sealed class MarketEngineTests
    {
        [TestMethod]
        public void FixedSeed_ProducesIdenticalPriceSequences()
        {
            var engineA = new MarketEngine(seed: 42);
            var engineB = new MarketEngine(seed: 42);
            DateTime t0 = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);

            for (int i = 1; i <= 20; i++)
            {
                DateTime ts = t0.AddMinutes(i);
                engineA.Tick(ts);
                engineB.Tick(ts);
            }

            foreach (CompanyDefinition def in CompanyCatalog.GetAll())
            {
                Stock a = engineA.GetStock(def.Symbol);
                Stock b = engineB.GetStock(def.Symbol);
                Assert.AreEqual(a.Price, b.Price, "Price mismatch for " + def.Symbol);
                Assert.AreEqual(a.PreviousPrice, b.PreviousPrice, "PreviousPrice mismatch for " + def.Symbol);
                Assert.AreEqual(a.PriceHistory.Count, b.PriceHistory.Count, "History count mismatch for " + def.Symbol);
            }
        }

        [TestMethod]
        public void PriceFloor_ClampsExtremeNegativeShocksAndNegativeEventsAtOneCent()
        {
            var market = new MarketEngine(seed: 7);

            market.ApplyMarketShock("BET", -99.999m);
            Stock bet = market.GetStock("BET");
            Assert.AreEqual(0.01m, bet.Price);

            var crashEvent = new MarketEvent(
                "test.crash",
                "Crash",
                "Extreme negative shock",
                new List<string> { "FRT" },
                -150m,
                0m,
                2);

            market.StartEvent(crashEvent);
            Stock frt = market.GetStock("FRT");
            Assert.AreEqual(0.01m, frt.Price);
        }

        [TestMethod]
        public void StartEvent_ValidatesInputsWithoutPartialMutation()
        {
            var market = new MarketEngine(seed: 99);
            decimal originalBetPrice = market.GetStock("BET").Price;

            Assert.ThrowsException<ArgumentNullException>(() => market.StartEvent(null));

            Assert.ThrowsException<ArgumentException>(() => market.StartEvent(new MarketEvent
            {
                Id = "  ",
                DurationTicks = 5,
                TargetSymbols = new List<string> { "BET" }
            }));

            Assert.ThrowsException<ArgumentException>(() => market.StartEvent(new MarketEvent
            {
                Id = "invalid.duration",
                DurationTicks = 0,
                TargetSymbols = new List<string> { "BET" }
            }));

            Assert.ThrowsException<ArgumentException>(() => market.StartEvent(new MarketEvent
            {
                Id = "empty.targets",
                DurationTicks = 3,
                TargetSymbols = new List<string>()
            }));

            Assert.ThrowsException<ArgumentException>(() => market.StartEvent(new MarketEvent(
                "partial.unknown",
                "Partial",
                "Includes unknown ticker",
                new List<string> { "BET", "NO_SUCH_STOCK" },
                25m,
                0.01m,
                3)));

            Assert.AreEqual(originalBetPrice, market.GetStock("BET").Price);
            Assert.AreEqual(0, market.GetActiveEvents().Count());

            var valid = new MarketEvent(
                "dup.id",
                "Valid",
                "Valid event",
                new List<string> { "BET" },
                10m,
                0m,
                3);
            market.StartEvent(valid);

            Assert.ThrowsException<InvalidOperationException>(() => market.StartEvent(new MarketEvent(
                "dup.id",
                "Duplicate",
                "Duplicate id",
                new List<string> { "FRT" },
                10m,
                0m,
                3)));
        }

        [TestMethod]
        public void StartEvent_AppliesInstantImpactAndExpiresAfterDurationTicks()
        {
            var market = new MarketEngine(seed: 1234);
            Stock bet = market.GetStock("BET");
            decimal before = bet.Price;

            var ev = new MarketEvent(
                "test.boost",
                "Boost",
                "Instant +20% and 2 ticks duration",
                new List<string> { "BET" },
                20m,
                0.02m,
                2);

            market.StartEvent(ev);

            Assert.AreEqual(before, bet.PreviousPrice);
            Assert.AreEqual(Math.Round(before * 1.20m, 2, MidpointRounding.AwayFromZero), bet.Price);
            Assert.AreEqual(1, market.GetActiveEvents().Count());
            Assert.AreEqual(2, ev.RemainingTicks);

            DateTime t0 = DateTime.UtcNow;
            market.Tick(t0.AddMinutes(1));
            Assert.AreEqual(1, market.GetActiveEvents().Count());
            Assert.AreEqual(1, ev.RemainingTicks);

            market.Tick(t0.AddMinutes(2));
            Assert.AreEqual(0, market.GetActiveEvents().Count());
        }

        [TestMethod]
        public void ProcessElapsedTime_TicksExactElapsedIntervalsAndCapsAt672()
        {
            var market = new MarketEngine(seed: 55);
            DateTime anchor = new DateTime(2026, 11, 26, 8, 0, 0, DateTimeKind.Utc);
            market.RestoreClock(anchor);

            // 90 real seconds => 3 ticks (30s each).
            int processed = market.ProcessElapsedTime(anchor.AddSeconds(100));
            Assert.AreEqual(3, processed);
            Assert.AreEqual(anchor.AddSeconds(90), market.LastMarketUpdate);

            // Huge jump => capped at 672 ticks.
            int capped = market.ProcessElapsedTime(anchor.AddDays(10));
            Assert.AreEqual(672, capped);
        }

        [TestMethod]
        public void LesterEventPresets_TargetExistingCatalogSymbolsWithPositiveDurations()
        {
            var market = new MarketEngine(seed: 1);
            MarketEvent[] presets = new[]
            {
                MarketEventFactory.CreateHotelBettaEvent(),
                MarketEventFactory.CreateHotelBilkintonEvent(),
                MarketEventFactory.CreateMultiTargetDebonaireEvent(),
                MarketEventFactory.CreateMultiTargetRedwoodEvent(),
                MarketEventFactory.CreateViceFruitEvent(),
                MarketEventFactory.CreateViceFacadeEvent(),
                MarketEventFactory.CreateBusVapidEvent(),
                MarketEventFactory.CreateConstructionGoldCoastEvent()
            };

            foreach (MarketEvent preset in presets)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(preset.Id));
                Assert.IsTrue(preset.DurationTicks > 0);
                Assert.IsTrue(preset.TargetSymbols.Count > 0);
                foreach (string symbol in preset.TargetSymbols)
                {
                    Assert.IsNotNull(market.GetStock(symbol), "Missing catalog symbol: " + symbol);
                }
            }
        }
    }
}
