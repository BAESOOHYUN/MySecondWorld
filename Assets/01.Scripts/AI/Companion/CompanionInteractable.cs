using MySecondWorld.Combat.Companion;

namespace MySecondWorld.AI.Companion
{
    public class CompanionInteractable : NPCInteractable
    {
        [UnityEngine.SerializeField] private CompanionAI _companionAI;

        public override void Interact()
        {
            if (_companionAI == null || !_companionAI.IsLocalCompanion)
                return; // 내 컴패니언이 아니면 대화 불가

            if (_companionAI != null && (_companionAI.IsInCombat || _companionAI.IsOwnerInCombat))
                return; // 컴패니언이 공격중이거나 내가 공격중이면 대화 불가

            base.Interact();
        }

        protected override void OnConversationStateChanged(bool paused)
        {
            if (_companionAI == null) return;

            if (paused) _companionAI.PauseFollow();
            else _companionAI.ResumeFollow();
        }
    }
}
