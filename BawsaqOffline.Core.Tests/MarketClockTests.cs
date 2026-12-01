using System;
using BawsaqOffline.Core.Time;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BawsaqOffline.Core.Tests
{
    [TestClass]
    public sealed class MarketClockTests
    {
        [TestMethod]
        public void GetElapsedTicks_ConvertsRealMinutesTo15InGameMinuteTicks()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MarketClock(start);

            // 1 GTA day = 48 real minutes = 96 ticks => 30 real seconds = 1 tick.
            Assert.AreEqual(0, clock.GetElapsedTicks(start.AddSeconds(29)));
            Assert.AreEqual(1, clock.GetElapsedTicks(start.AddSeconds(30)));
            Assert.AreEqual(2, clock.GetElapsedTicks(start.AddMinutes(1)));
            Assert.AreEqual(96, clock.GetElapsedTicks(start.AddMinutes(48)));
        }

        [TestMethod]
        public void GetElapsedTicks_NeverReturnsNegativeTicks()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MarketClock(start);

            Assert.AreEqual(0, clock.GetElapsedTicks(start));
            Assert.AreEqual(0, clock.GetElapsedTicks(start.AddMinutes(-10)));
        }

        [TestMethod]
        public void GetElapsedTicks_CapsCatchUpAtSevenInGameDays()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MarketClock(start);

            // MaxCatchUpTicks = 96 * 7 = 672 ticks (336 real minutes).
            Assert.AreEqual(672, clock.GetElapsedTicks(start.AddDays(30)));
        }

        [TestMethod]
        public void Advance_MovesLastUpdateOnlyForPositiveTickCounts()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MarketClock(start);

            clock.Advance(0);
            Assert.AreEqual(start, clock.LastUpdate);

            clock.Advance(-5);
            Assert.AreEqual(start, clock.LastUpdate);

            clock.Advance(4);
            Assert.AreEqual(start.AddMinutes(2), clock.LastUpdate);
        }

        [TestMethod]
        public void GetTickTime_ReturnsSequentialTickTimestampsAndRejectsNonPositiveTickNumber()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MarketClock(start);

            Assert.AreEqual(start.AddSeconds(30), clock.GetTickTime(1));
            Assert.AreEqual(start.AddMinutes(5), clock.GetTickTime(10));

            Assert.ThrowsException<ArgumentOutOfRangeException>(() => clock.GetTickTime(0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => clock.GetTickTime(-1));
        }

        [TestMethod]
        public void Synchronize_ResetsLastUpdate()
        {
            DateTime start = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            DateTime synced = start.AddHours(3);
            var clock = new MarketClock(start);

            clock.Synchronize(synced);

            Assert.AreEqual(synced, clock.LastUpdate);
        }
    }
}
