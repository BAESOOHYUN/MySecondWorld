using System.Collections.Generic;
using Cleverous.VaultInventory;
using UnityEngine;

// 소모 아이템 
namespace MySecondWorld.Inventory.Items
{
    public class ConsumableItem : UseableItem
    {
        public AudioClip ConsumeSound;

        // 아이템이 가진 효과 목록 (힐, 부활, 버프, 디버프, 퀘스트 해금 등)
        public List<ItemEffectSO> Effects = new();

        public override void UseBegin(IUseInventory user)
        {
            // TODO: 사운드 재생은 전용 오디오 시스템 구축 후 ConsumeSound를 연결.
            // PlayClipAtPoint는 소비마다 GameObject 생성/파괴 + 서버(헤드리스)에서도 동일 실행되어 낭비됨.
            if (ConsumeSound != null)
                AudioSource.PlayClipAtPoint(ConsumeSound, user.MyTransform.position, 0.7f);

            if (Mirror.NetworkServer.active)   // 서버가 돌고 있을 때만 차감
            { 
                user.Inventory.DoTake(this, 1); // this(= 지금 쓴 소모품)를 가방에서 1개 뺀다
            }
        }

        public override void UseFinish(IUseInventory user)
        {
            throw new System.NotImplementedException();
        }

        public override void UseCancel(IUseInventory user)
        {
            throw new System.NotImplementedException();
        }

        // 가진 효과를 모두 실행. 하나라도 적용되면 true
        public bool TryApplyEffects(GameObject target)
        {
            bool applied = false;
            foreach (var effect in Effects)
                if (effect != null) applied |= effect.TryApply(target);
            return applied;
        }

        // 이 종류의 효과를 가졌는지 (포션 개수 세기, 포션 찾기용)
        public bool HasEffect<T>() where T : ItemEffectSO
        {
            foreach (var effect in Effects)
                if (effect is T) return true;
            return false;
        }
    }
}