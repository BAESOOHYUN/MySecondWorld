using Mirror;
using UnityEngine;
using MySecondWorld.Combat.Vfx;

namespace MySecondWorld.Combat
{
    // 전투 연출(피격·사망 이펙트, 피격·사망 애니메이션)을 재생만 한다.
    // 네트워크는 모른다: '언제' 재생할지는 NetworkActorHealth 쪽이 RPC로 받아 정하고, 여기는 받은 대로 재생한다.

    [DisallowMultipleComponent] // 한 게임오브젝트에 이 컴포넌트를 두 개 이상 붙이지 못함
    public class ActorCombatVisual : MonoBehaviour
    {
        [Header("VFX")]
        [SerializeField] private CombatVfxDefaultsSO _vfxDefaults;

        [Header("애니메이션")]
        [SerializeField] private Animator _animator;               // 비우면 자식에서 찾는다
        [SerializeField] private NetworkAnimator _networkAnimator; // 비우면 같은 오브젝트에서 찾는다 (없어도 됨)

        #region 애니메이터 파라미터
        // 애니메이터 파라미터·상태 이름을 숫자(해시)로 미리 바꿔 둔다. 문자열 비교보다 빠르고 오타를 한 곳에서 잡는다
        private static readonly int HitTrigger = Animator.StringToHash("HitTrigger");
        private static readonly int DeathTrigger = Animator.StringToHash("DeathTrigger");
        private static readonly int DeadPoseTrigger = Animator.StringToHash("DeadPoseTrigger");
        private static readonly int DeathState = Animator.StringToHash("Death");
        private static readonly int MoveBlendTreeState = Animator.StringToHash("MoveBlendTree");
        private static readonly int SpeedParam = Animator.StringToHash("Speed");
        #endregion

        // 인스펙터에서 비워 둔 참조를 채운다
        private void Awake()
        {
            if (_animator == null) _animator = GetComponentInChildren<Animator>();
            if (_networkAnimator == null) _networkAnimator = GetComponent<NetworkAnimator>();
        }

        #region VFX 재생 메서드 2개

        // 피격 이펙트를 position에 띄운다
        // overridePrefab: 스킬 전용 이펙트(5단계에서 사용). null이면 공용 피격 이펙트
        public void PlayHitVfx(Vector3 position, GameObject overridePrefab = null)
        {
            var prefab = overridePrefab != null
                ? overridePrefab
                : (_vfxDefaults != null ? _vfxDefaults.HitVfxPrefab : null);
            if (prefab == null) return;
            CombatVfxSpawner.Spawn(prefab, position, Quaternion.identity);
        }

        // 사망 이펙트를 position에 띄운다
        public void PlayDeathVfx(Vector3 position)
        {
            if (_vfxDefaults == null || _vfxDefaults.DeathVfxPrefab == null) return;
            CombatVfxSpawner.Spawn(_vfxDefaults.DeathVfxPrefab, position, Quaternion.identity);
        }

        #endregion

        #region 애니메이터 트리거 도우미
        // 이 컴퓨터가 애니메이터 권한자인가 (NetworkAnimator가 없으면 동기화할 게 없으니 true)
        // 플레이어 = 본인 클라(Client Authority 켜짐), 컴패니언·몬스터 = 서버(꺼짐)
        private bool HasAnimatorAuthority =>
            _networkAnimator == null ||
            (_networkAnimator.clientAuthority ? _networkAnimator.isOwned : _networkAnimator.isServer);


        // 트리거를 켠다. 권한자만 켤 수 있고, NetworkAnimator가 나머지 컴퓨터에 퍼뜨린다
        private void SetTriggerSynced(int trigger)
        {
            if (!HasAnimatorAuthority)
            {
                // 권한 없는 곳에서 켜면 내 화면에서만 모션이 재생됨
                Debug.LogWarning($"[ActorCombatVisual] 권한자가 아닌 곳에서 트리거를 켜려 함 — {name}", this);
                return;
            }
            if (_networkAnimator != null) _networkAnimator.SetTrigger(trigger);
            else if (_animator != null) _animator.SetTrigger(trigger);
        }

        // 트리거를 끈다. 권한자면 나머지에도 퍼뜨리고, 아니면 내 컴퓨터 것만 끈다(뒷정리용)
        private void ResetTriggerSyncedOrLocal(int trigger)
        {
            // 끄기는 남은 찌꺼기를 치우는 뒷정리. 내 화면에서만 해도 어긋날 게 없다.
            if (HasAnimatorAuthority && _networkAnimator != null) _networkAnimator.ResetTrigger(trigger);
            else if (_animator != null) _animator.ResetTrigger(trigger);
        }

        #endregion

        #region 애니메이션 재생
        // ───────── 애니메이션 동기화 규칙 ─────────
        // 애니메이션은 '권한자' 한 곳에서만 바꾼다. 다른 컴퓨터에는 NetworkAnimator가 퍼뜨린다.
        //   - 트리거 켜기·끄기 → _networkAnimator로 직접 (SetTriggerSynced / ResetTriggerSyncedOrLocal)
        //   - 상태 점프(Play)   → _animator만 바꾸면 NetworkAnimator가 감지해서 퍼뜨림
        //
        // ┌─────┬────────┬────────────────────────┐
        // │ 캐릭터   │ 권한자         │ 누가 무엇을 부르나                             │
        // ├─────┼────────┼────────────────────────┤
        // │ 플레이어 │ 본인 클라      │ 본인 클라: 피격·사망 모션, 부활 시 이동 복귀  │
        // │ 컴패니언 │ 서버           │ 서버: 쓰러진 자세(재소환, 트리거), 부활 시 이동 복귀 │
        // │          │                │ 각 클라: 외형 파츠가 붙은 뒤 쓰러진 자세       │
        // │ 몬스터   │ 서버           │ 각 클라: 풀 재사용 시 초기화(Rebind)           │
        // └─────┴────────┴────────────────────────┘
        // ※ 컴패니언·몬스터의 피격·사망 모션은 4단계에서는 각자의 AI(CompanionAI·MonsterAI)가 직접 켠다

        // [권한자] 피격 모션 재생
        // 권한자: 플레이어 = 본인 클라 / 컴패니언·몬스터 = 서버
        // 권한자에서 부르면 → 모든 화면에서 피격 모션 (NetworkAnimator가 퍼뜨림)
        // 그 외에서 부르면 → 경고 로그만 남고 아무 일 없음
        public void PlayHitAnimation() => SetTriggerSynced(HitTrigger);

        // [권한자] 사망 모션 재생. 남아 있는 피격 트리거가 사망 모션을 덮지 않게 먼저 끈다
        // 권한자: 플레이어 = 본인 클라 / 컴패니언·몬스터 = 서버
        // 권한자에서 부르면 → 모든 화면에서 쓰러진다 (NetworkAnimator가 퍼뜨림)
        // 그 외에서 부르면 → 경고 로그만 남고 아무 일 없음
        public void PlayDeathAnimation()
        {
            ResetTriggerSyncedOrLocal(HitTrigger);
            SetTriggerSynced(DeathTrigger);
        }

        // [권한자] 쓰러진 마지막 자세로 바꾸고, 모든 화면에 퍼뜨린다 (사망 모션 없이)
        // 권한자: 플레이어 = 주인 클라 / 컴패니언 = 서버
        // 부르는 곳: CompanionHealth.RestoreHP(HP 0으로 재소환), PlayerHealth.TargetShowDeadPose(죽은 채 재접속)
        // 트리거라서 스폰 직후에도 NetworkAnimator가 다른 화면에 보낸다 (상태 점프 Play는 스폰 직후엔 안 보냄)
        // 권한자가 아닌 곳에서 부르면 경고 로그만 남는다
        // ※ 이미 쓰러진 상태에서 부르면 트리거가 소모되지 않고 남아 부활 직후 다시 쓰러진다 → 재소환·재접속에서만 쓸 것
        public void ShowDeadPoseSynced()
        {
            ResetTriggerSyncedOrLocal(HitTrigger);
            SetTriggerSynced(DeadPoseTrigger);
        }

        // [각 컴퓨터] 내 화면의 컴패니언만 쓰러진 마지막 자세로 다시 맞춘다 (다른 화면에는 안 보냄)
        // 부르는 곳: CompanionHealth.HandleAppearanceApplied — 외형 파츠가 내 컴퓨터에 늦게 붙은 뒤, 죽어 있으면
        // 이미 쓰러진 자세면 아무것도 안 한다 (대부분 이미 쓰러져 있어서 확인용에 가깝다)
        // 호스트에서는 서버이기도 해서 바뀐 자세가 퍼질 수 있지만, 다른 화면도 이미 쓰러져 있어 문제없다
        public void ShowDeadPoseLocal()
        {
            if (_animator == null) return;

            // 이미 쓰러지는 중이면 건드리지 않는다 (모션이 처음부터 다시 튀는 것 방지)
            if (_animator.GetCurrentAnimatorStateInfo(0).shortNameHash == DeathState
                || _animator.GetNextAnimatorStateInfo(0).shortNameHash == DeathState) return;

            ResetTriggerSyncedOrLocal(DeathTrigger);
            ResetTriggerSyncedOrLocal(HitTrigger);
            _animator.Play(DeathState, 0, 1f); // 1f = 마지막 프레임. 권한자면 NetworkAnimator가 전파
        }

        // 기본 이동 모션으로 되돌린다 (부활할 때). Death 상태에는 나가는 전환이 없어서 직접 옮긴다
        // 권한자: 플레이어 = 본인 클라 / 컴패니언·몬스터 = 서버
        // 권한자에서 부르면 → 모든 화면에서 일어난다 (NetworkAnimator가 퍼뜨림)
        // 그 외에서 부르면 → 내 화면에서만 일어난다 (다른 컴퓨터는 그대로)
        //                     실제로 그 외에서 부르는 곳은 없다
        public void ResetToMoveBlendTree()
        {
            if (_animator == null) return;
            ResetTriggerSyncedOrLocal(DeathTrigger);
            ResetTriggerSyncedOrLocal(DeadPoseTrigger);
            ResetTriggerSyncedOrLocal(HitTrigger);
            _animator.Play(MoveBlendTreeState, 0, 0f);
        }

        // 애니메이터를 처음 상태로 초기화한다 (풀에서 다시 나온 몬스터의 지난 모션 찌꺼기 제거)
        // 권한자: 플레이어 = 본인 클라 / 컴패니언·몬스터 = 서버
        // 권한자에서 부르면 → 내 화면 초기화 + 바뀐 상태가 NetworkAnimator로 퍼질 수 있음
        //   (호스트 모드에서 몬스터가 스폰될 때. 스폰 직후라 다른 화면도 어차피 기본 상태라 문제없음)
        // 그 외에서 부르면 → 내 화면에서만 초기화 (다른 컴퓨터는 그대로)
        //   쓰는 곳: 몬스터가 풀에서 다시 나올 때 각 클라(OnStartClient)
        public void ResetAnimatorState()
        {
            if (_animator == null) return;
            _animator.Rebind();
            _animator.Update(0f);
        }

        // 애니메이터에 이 이름의 float 파라미터가 있는지 (없는 파라미터를 읽으면 경고가 뜬다)
        private bool HasFloatParameter(int hash)
        {
            foreach (AnimatorControllerParameter p in _animator.parameters)
                if (p.nameHash == hash && p.type == AnimatorControllerParameterType.Float) return true;
            return false;
        }

        // [내 화면만] 초상화 촬영용: 누워 있어도 찍는 순간만 선 자세로 계산해 render를 부르고, 원래 자세로 되돌린다
        // 계산 → 촬영 → 복귀가 이 함수 안에서 끝나므로 메인 카메라에는 선 자세가 한 번도 안 그려진다
        // NetworkAnimator는 FixedUpdate에서 모션 변화를 검사하는데, 그때는 이미 원래 모션이라 다른 화면에 안 퍼진다
        public void RenderInStandingPose(System.Action render)
        {
            if (_animator == null)
            {
                render();
                return;
            }

            // 걸려 있던 Play(예: 부활의 일어서기)를 먼저 반영해야, 되돌릴 때 그걸 지우지 않는다
            _animator.Update(0f);
            // 지금 모션과 그 모션의 몇 % 지점인지 기억
            AnimatorStateInfo before = _animator.GetCurrentAnimatorStateInfo(0);

            // 기본 레이어(0번) 위의 레이어(예: 활 조준 상체)는 찍는 동안 끈다
            // — 몸통·고개가 돌아가 얼굴이 비뚤게 찍히는 버그 때문에 추가 
            float[] weights = new float[_animator.layerCount];
            for (int i = 1; i < weights.Length; i++)
            {
                weights[i] = _animator.GetLayerWeight(i);
                _animator.SetLayerWeight(i, 0f);
            }
            // 움직이는 중이면 MoveBlendTree가 달리기 자세(앞으로 숙임)가 된다 → 찍는 동안 속도 0
            bool hasSpeed = HasFloatParameter(SpeedParam);
            float speed = hasSpeed ? _animator.GetFloat(SpeedParam) : 0f;
            if (hasSpeed) _animator.SetFloat(SpeedParam, 0f);

            // 선 자세로 바꾸고 바로 계산 (Update(0f): 시간은 안 흐르고 자세만 계산, T포즈 때 쓴 방법)
            _animator.Play(MoveBlendTreeState, 0, 0f);
            _animator.Update(0f);
            render();

            // 레이어 가중치, 원래 모션의 같은 지점 순서로 되돌리고 다시 계산
            for (int i = 1; i < weights.Length; i++)
                _animator.SetLayerWeight(i, weights[i]);
            _animator.Play(before.fullPathHash, 0, before.normalizedTime);
            _animator.Update(0f);

            // 스피드를 다시 되돌림
            if (hasSpeed) _animator.SetFloat(SpeedParam, speed);

            // 원래 모션의 같은 지점으로 되돌리고 다시 계산
            _animator.Play(before.fullPathHash, 0, before.normalizedTime);
            _animator.Update(0f);
        }

        #endregion
    }
}