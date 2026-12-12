namespace Crusader.Game
{
    internal sealed class TimberImport
    {
        private const int RetryTicks = 600, UnconfirmedLimit = 2;
        private int lastRequest = -1, nextRequest, previousStock, previousPads, unconfirmed;
        private bool awaitingReceipt;

        internal bool MayRequest(int clock, int lastReceipt, int stock, int pads,
            int gold, int price, int amount, int stockTarget)
        {
            if (clock < nextRequest) return false;

            bool storageChanged = stock != previousStock || pads != previousPads;
            if (storageChanged || lastRequest >= 0 && lastReceipt > lastRequest)
                unconfirmed = 0;
            else if (awaitingReceipt)
                unconfirmed++;
            awaitingReceipt = false;

            return unconfirmed < UnconfirmedLimit && pads > 0 && price > 0 && amount > 0 &&
                gold - price >= WorkforceBudget.OperatingCashReserve && stock <= stockTarget - amount;
        }

        internal void Requested(int clock, int stock, int pads)
        {
            lastRequest = clock;
            nextRequest = clock + RetryTicks;
            previousStock = stock;
            previousPads = pads;
            awaitingReceipt = true;
        }
    }
}
