using System;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    [Serializable]
    public class CoopPerkModule : PerkModule
    {
        [NonSerialized] protected Perk Owner;

        protected ENT_Player Player => Owner != null ? ENT_Player.GetPlayer() : null;

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            Owner = p;
        }
    }
}
