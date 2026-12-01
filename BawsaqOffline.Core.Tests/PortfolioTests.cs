using System;
using BawsaqOffline.Core.Engine;
using BawsaqOffline.Core.Models;
using BawsaqOffline.Core.Trading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BawsaqOffline.Core.Tests
{
    [TestClass]
    public sealed class PortfolioTests
    {
        [TestMethod]
        public void Buy_AccumulatesSharesAndRejectsInvalidInputs()
        {
            var portfolio = new Portfolio();
            var stock = new Stock("BET", "Betta Pharmaceuticals", 100.00m, 0.05m, 0.0001m, StockExchange.BAWSAQ);

            Assert.IsFalse(portfolio.Buy(null, 5));
            Assert.IsFalse(portfolio.Buy(stock, 0));
            Assert.IsFalse(portfolio.Buy(stock, -3));
            Assert.AreEqual(0L, portfolio.GetShares("BET"));

            Assert.IsTrue(portfolio.Buy(stock, 10));
            Assert.IsTrue(portfolio.Buy(stock, 15));
            Assert.AreEqual(25L, portfolio.GetShares("BET"));
        }

        [TestMethod]
        public void Buy_RejectsOverflowPastLongMaxValue()
        {
            var portfolio = new Portfolio();
            var stock = new Stock("BET", "Betta Pharmaceuticals", 100.00m, 0.05m, 0.0001m, StockExchange.BAWSAQ);

            Assert.IsTrue(portfolio.Buy(stock, long.MaxValue - 5));
            Assert.IsFalse(portfolio.Buy(stock, 6));
            Assert.AreEqual(long.MaxValue - 5, portfolio.GetShares("BET"));
        }

        [TestMethod]
        public void Sell_DecrementsAndRemovesZeroHoldings_RejectsInsufficientOrInvalid()
        {
            var portfolio = new Portfolio();
            var stock = new Stock("FRT", "Fruit", 100.00m, 0.05m, 0.0001m, StockExchange.BAWSAQ);

            Assert.IsFalse(portfolio.Sell(null, 1));
            Assert.IsFalse(portfolio.Sell(stock, 0));
            Assert.IsFalse(portfolio.Sell(stock, -2));
            Assert.IsFalse(portfolio.Sell(stock, 1));

            Assert.IsTrue(portfolio.Buy(stock, 10));
            Assert.IsFalse(portfolio.Sell(stock, 11));
            Assert.AreEqual(10L, portfolio.GetShares("FRT"));

            Assert.IsTrue(portfolio.Sell(stock, 4));
            Assert.AreEqual(6L, portfolio.GetShares("FRT"));

            Assert.IsTrue(portfolio.Sell(stock, 6));
            Assert.AreEqual(0L, portfolio.GetShares("FRT"));
            Assert.IsFalse(portfolio.Sell(stock, 1));
        }

        [TestMethod]
        public void GetTotalValue_SumsMarketPricesAcrossHoldingsAndValidatesMarket()
        {
            var market = new MarketEngine(seed: 123);
            var portfolio = new Portfolio();

            Assert.ThrowsException<ArgumentNullException>(() => portfolio.GetTotalValue(null));

            Stock bet = market.GetStock("BET");
            Stock vap = market.GetStock("VAP");
            Assert.IsNotNull(bet);
            Assert.IsNotNull(vap);

            Assert.IsTrue(portfolio.Buy(bet, 3));
            Assert.IsTrue(portfolio.Buy(vap, 2));
            portfolio.RestoreHolding("UNKNOWN_TICKER", 50);

            decimal expected = bet.Price * 3m + vap.Price * 2m;
            Assert.AreEqual(expected, portfolio.GetTotalValue(market));

            market.ApplyMarketShock("BET", 25m);
            decimal updatedExpected = bet.Price * 3m + vap.Price * 2m;
            Assert.AreEqual(updatedExpected, portfolio.GetTotalValue(market));
        }

        [TestMethod]
        public void RestoreHoldingAndClearHoldings_RespectValidityRules()
        {
            var portfolio = new Portfolio();

            portfolio.RestoreHolding(null, 10);
            portfolio.RestoreHolding("   ", 10);
            portfolio.RestoreHolding("BET", 0);
            portfolio.RestoreHolding("BET", -5);
            Assert.AreEqual(0L, portfolio.GetShares("BET"));

            portfolio.RestoreHolding("BET", 42);
            Assert.AreEqual(42L, portfolio.GetShares("BET"));

            portfolio.ClearHoldings();
            Assert.AreEqual(0L, portfolio.GetShares("BET"));
        }
    }
}
