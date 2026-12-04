using MySecondWorld.Combat;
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

            if (_companionAI.IsDown) return;   // 죽은 컴패니언은 대화·상점 불가

            if (_companionAI != null && (((ICombatant)_companionAI).IsInCombat || _companionAI.IsOwnerInCombat))
                return; // 컴패니언이 공격중이거나 내가 공격중이면 대화 불가

            base.Interact();
        }

        protected override void OnConversationStateChanged(bool paused)
        {
            if (_companionAI == null) return;

            if (paused)
            {
                _companionAI.PauseFollow();
                _companionAI.AliveChanged += HandleAliveChanged;   // 열려 있는 동안만 지켜본다
                _companionAI.CombatChanged += HandleCombatChanged;
            }
            else
            {
                _companionAI.AliveChanged -= HandleAliveChanged;
                _companionAI.CombatChanged -= HandleCombatChanged;
                _companionAI.ResumeFollow();
            }
        }

        // 대화·상점을 열어 둔 채 죽으면 닫는다
        // 닫히는 시점: AliveChanged는 사망 모션이 끝나고 MarkDead가 불린 뒤에 온다.
        // 그래서 창은 HP가 0이 된 순간이 아니라 쓰러지는 모션 뒤에 닫힌다.
        private void HandleAliveChanged(bool alive)
        {
            if (!alive) CloseInteraction();
        }

        // 대화·상점을 열어 둔 채 전투가 시작되면 닫는다
        private void HandleCombatChanged(bool inCombat)
        {
            if (inCombat) CloseInteraction();
        }
    }
}
