using System;

namespace Crusader.Game
{
    internal sealed class WorkforceBudget
    {
        internal const int BaseReserve = 2, OperatingCashReserve = 200;
        internal int Awake { get; private set; }
        internal int Required { get; private set; }
        internal int Assigned { get; private set; }
        internal int EssentialVacancies { get; private set; }
        internal int CoreVacancies { get; private set; }
        internal bool TimberStaffed { get; private set; }
        internal bool FoodStaffed { get; private set; }
        private bool hasTimber, hasFood;

        internal int Vacancies { get { return Required-Assigned; } }
        internal int Reserve { get { return BaseReserve + Math.Min(4,Math.Max(EssentialVacancies,Math.Min(2,Vacancies))); } }

        internal static bool Timber(int type) { return type==3; }
        internal static bool Food(int type) { return type==7 || type==17 || type==30 || type==32 || type==33 || type==34; }
        private static bool EdibleOutput(int type) { return type==7 || type==17 || type==32 || type==33; }
        internal static bool Essential(int type)
        { return Timber(type) || Food(type) || type==4 || type==5 || type==20; }

        internal void Observe(int type,int sleep,int assigned,int required,bool usable=true)
        {
            if(sleep!=0 || required<=0 || assigned<0 || assigned>required)return;
            Awake++;
            Required+=required;
            Assigned+=assigned;
            if(!usable)return;
            if(Essential(type))EssentialVacancies+=required-assigned;
            if(Timber(type) || Food(type))CoreVacancies+=required-assigned;
            hasTimber|=Timber(type);
            hasFood|=EdibleOutput(type);
            TimberStaffed|=Timber(type) && assigned>0;
            FoodStaffed|=EdibleOutput(type) && assigned>0;
        }

        internal bool FirstFoodOrTimber(int type)
        { return Timber(type) && !hasTimber || EdibleOutput(type) && !hasFood; }

        internal bool MayOpen(int type,int required,int available,int pending,bool supplyStalled=false)
        {
            if(required==0)return true;
            if(pending!=0)return false;
            if(FirstFoodOrTimber(type))return available>=BaseReserve+required;
            if(!Essential(type) && (EssentialVacancies!=0 || supplyStalled))return false;
            return available>=Reserve+Vacancies+required;
        }

        internal bool MayHire(int available,int pending)
        { return available-pending>Reserve; }

        internal bool CoreReady(bool timberServed,bool foodServed)
        {
            return CoreVacancies==0 && timberServed && foodServed;
        }

        internal bool MayHireRegular(int available,int pending,bool timberServed,bool foodServed)
        {
            return CoreReady(timberServed,foodServed) && MayHire(available,pending);
        }

        internal static bool PaidSupply(int clock, int previous, int latest, int cash, int stock, int desired)
        {
            return previous >= 0 && previous < latest && latest <= clock && clock - previous <= 6000 &&
                cash >= OperatingCashReserve && stock >= desired;
        }

        internal static bool EmergencyAllowance(int requests, int now, int next)
        {
            return requests < 3 && now >= next;
        }

        internal bool MayHireDefender(int available,int pending,int closeThreat,int stationed)
        {
            int wanted=Math.Min(12,Math.Max(4,(closeThreat+1)/2));
            return available-pending>1 && closeThreat>=7 && stationed<wanted;
        }
    }

    internal sealed class WorkforceOutput
    {
        private int lastOutput=-1, lastTotal;
        internal bool Delivered { get; private set; }
        internal int LastTotal { get { return lastTotal; } }

        internal void Observe(int clock,int total,bool staffed)
        {
            if(!staffed) {
                lastOutput=-1;
                Delivered=false;
            } else if(lastOutput<0 || total<lastTotal) {
                lastOutput=clock;
                Delivered=false;
            } else if(total>lastTotal) {
                lastOutput=clock;
                Delivered=true;
            }
            lastTotal=total;
        }

        internal bool Stalled(int clock)
        { return lastOutput>=0 && clock-lastOutput>=2400; }
    }
}
