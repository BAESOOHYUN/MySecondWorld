using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using VContainer;

namespace MySecondWorld.Customization
{
    public abstract class CharacterCustomizerBase : MonoBehaviour
    {
        [SerializeField] Transform _partRoot; // Modular_Characters
        // 이 캐릭터의 애니메이터 (자기 오브젝트 → 없으면 부모). 처음 찾을 때 기억해 둔다
        private Animator _animator;
        private Animator CharacterAnimator =>
            _animator != null ? _animator : (_animator = GetComponentInParent<Animator>());


        #region DI
        private AvatarPartKeyTableSO _avatarPartKeyTable;
        private CharacterAppearanceSO _defaultAppearanceSO;
        #endregion

        #region 상태
        protected CharacterAppearanceData _currentAppearance;   // desired — 사용자가 마지막으로 "직접 고른" 값
        private CharacterAppearanceData _lastAppliedVisible;    // visible — 직전에 실제로 렌더링(인스턴스화)한 값
        private readonly struct PartInstance
        {
            public readonly GameObject Instance;
            public readonly AsyncOperationHandle<GameObject> Handle;

            public PartInstance(GameObject instance, AsyncOperationHandle<GameObject> handle)
            {
                Instance = instance;
                Handle = handle;
            }
        }

        private readonly Dictionary<PartType, PartInstance> _activePartInstances = new(); // 지금 캐릭터에 실제로 꽂혀 있는 파츠 오브젝트의 장부
        private readonly Dictionary<string, Transform> _boneMap = new();
        private readonly HashSet<PartType> _loadingParts = new(); //연타방지
        private readonly SemaphoreSlim _appearanceLock = new(1, 1); //동시에 ReplaceWholeAppearance/SetPart가 겹쳐 돌지 못하게 세마포어로 직렬화
                                                                    //(처음 허용 수, 최대 허용 수)한 번에 한 작업만 들어가고 나머지는 줄을 섬
        private int _applyTicket;   // 가장 최근 ReplaceWholeAppearance 요청의 번호
        public event System.Action AppearanceApplied;    // 파츠 인스턴스화 완료 시점 알림 — 초상화 캡처처럼 "완성된 모습"이 필요한 쪽에서 구독
        
        // 파츠별 subtype 후보가 여러 개일 때, 사용자가 마지막으로 직접 고른 인덱스를 기억 —
        // FindSubtypeIndex가 무조건 첫 후보를 고르는 대신 "사용자의 최근 선택을 우선"하게 함
        private readonly Dictionary<(PartType part, string subtype), int> _lastSelectedIndexByPartAndSubtype = new();

        private static readonly Dictionary<ColorTarget, string> ColorProps = new()
        {
            [ColorTarget.Primary]            = "_Color_Primary",
            [ColorTarget.Secondary]          = "_Color_Secondary",
            [ColorTarget.LeatherPrimary]     = "_Color_Leather_Primary",
            [ColorTarget.LeatherSecondary]   = "_Color_Leather_Secondary",
            [ColorTarget.MetalPrimary]       = "_Color_Metal_Primary",
            [ColorTarget.MetalSecondary]     = "_Color_Metal_Secondary",
            [ColorTarget.MetalDark]          = "_Color_Metal_Dark",
            [ColorTarget.Hair]               = "_Color_Hair",
            [ColorTarget.Skin]               = "_Color_Skin",
            [ColorTarget.Stubble]            = "_Color_Stubble",
            [ColorTarget.Scar]               = "_Color_Scar",
            [ColorTarget.Eyes]               = "_Color_Eyes",
            [ColorTarget.BodyArt]            = "_Color_BodyArt",
        };

        #endregion

        #region 초기화
        [Inject]
        public void Construct(
            AvatarPartKeyTableSO avatarPartKeyTable,
            CharacterAppearanceSO defaultAppearanceSO)
        {
            _avatarPartKeyTable = avatarPartKeyTable;
            _defaultAppearanceSO = defaultAppearanceSO;
        }

        protected virtual void Start()
        {
            var anim = CharacterAnimator;

            // ★중요! 이 설정을 안하면 T포즈로 굳는다.
            if (anim != null)
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;


            if (_defaultAppearanceSO == null) return; // 옷 데이터를 못 받았으면(서버 NPC) 옷을 입히지 않는다
            
            // 디폴트 SO로 외형 적용
            ReplaceWholeAppearance(_defaultAppearanceSO.DefaultAppearance).Forget();
        }

        protected virtual void OnDestroy()
        {
            _appearanceLock.Dispose();
        }
        #endregion

        #region 공개 API
        // 전체 외형 "통째로 다시" 교체 (로그인 시 / 랜덤 / 불러오기)
        public async UniTask ReplaceWholeAppearance(CharacterAppearanceData data)
        {
            Debug.Log($"[CustomizerBase] ReplaceWholeAppearance 시작! Gender={data.Gender}, Head={data.Head}, Torso={data.Torso}, Hair={data.Hair}, Table={(_avatarPartKeyTable != null ? "OK" : "NULL")}, PartRoot={(_partRoot != null ? _partRoot.name : "NULL")}");
            int ticket = ++_applyTicket;
            await _appearanceLock.WaitAsync(); //레이스컨디션을 막음
            try
            {
                if (ticket != _applyTicket) return;   // 기다리는 동안 더 새 요청이 왔으니 건너뛴다
                _currentAppearance = data;                  // desired 통째로 교체
                _lastSelectedIndexByPartAndSubtype.Clear(); // 세션 캐시 리셋 (기존과 동일)

                if (_avatarPartKeyTable == null)
                {
                    Debug.LogError($"[{name}] AvatarPartKeyTableSO가 null이라 외형을 로드할 수 없습니다!");
                    return;
                }

                // ApplyDirectSelectionRules(Stage1/Type-2)는 호출하지 않는다 — 2026-07-18 확정.
                // 로드된 데이터가 설령 앞뒤가 안 맞아도(예: 예전에 억제된 상태로 저장됐어도)
                // ComputeVisibleAppearance(Stage2)가 매번 desired만 보고 일관된 visible을 계산한다.
                var visible = MutualExclusionResolver.ComputeVisibleAppearance(
                    _currentAppearance, data.Gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);
                Debug.Log($"[CustomizerBase] visible 계산 완료: Head={visible.Head}, Torso={visible.Torso}, Hair={visible.Hair}");

                // 본 맵을 병렬(25개 파츠를 동시에) 로드 전에 1회 구성 (race condition 방지)
                // _boneMap은 이미 완성된 상태라 읽기만 하면 됨.
                EnsureBoneMap();

                bool fullRebuild = _lastAppliedVisible.Gender != data.Gender; // 성별이 다를 때만 풀빌드,
                                                                              // 같은 성별인채 파츠만 바뀌면 개별 빌드
                var tasks = new List<UniTask>();
                foreach (PartType part in System.Enum.GetValues(typeof(PartType)))
                {
                    // 성별같고, 바꾸려는 파츠 번호도 직전과 같고, 안 입는 자리이거나 실제로 그 파츠가 이미 꽂혀 있다 -> 유지
                    bool same = !fullRebuild && visible[part] == _lastAppliedVisible[part]
                                && (visible[part] == -1 || _activePartInstances.ContainsKey(part));
                    if (same) continue;
                    tasks.Add(ReplacePartInstance(part, visible[part], data.Gender));
                }

                // WhenAll로 동시 로드
                await UniTask.WhenAll(tasks);

                _lastAppliedVisible = visible;
                ReapplyColors();

                // 새 파츠를 다 붙인 뒤 애니메이터를 지금 한 번 돌려 뼈 자세를 잡는다
                // 그 프레임의 애니메이션 계산이 끝난 뒤에 생긴 캐릭터는 이게 없으면 그 프레임에 T포즈로 그려진다
                // (예전 무기 교체 T포즈 B6와 같은 해법)
                if (CharacterAnimator != null) CharacterAnimator.Update(0f);

                OnAppearanceChanged();
                AppearanceApplied?.Invoke();
                Debug.Log($"[CustomizerBase] ✅ ReplaceWholeAppearance 완료! 인스턴스화된 파츠 수={_activePartInstances.Count}");
            }
            finally
            {
                _appearanceLock.Release();
            }
        }

        // 단일 파츠 변경 (UI 버튼에서 호출). 연타 방지 필요
        public async UniTask ReplaceSinglePart(PartType part, int index)
        {
            if (_loadingParts.Contains(part)) return;  // 파츠 하나 단위 가드 — 2026-07-18 확정, 확장 안 함
            
            _loadingParts.Add(part);
            await _appearanceLock.WaitAsync();
            try
            {
                var previousVisible = _lastAppliedVisible; // 직전에 실제로 렌더링했던 상태
                var gender = _currentAppearance.Gender;
                _currentAppearance[part] = index;           // desired 갱신
                RecordLastSelected(part, index, gender);     // 사용자 취향 캐시 갱신 (직접 선택만 기록)

                MutualExclusionResolver.ApplyDirectSelectionRules(
                    ref _currentAppearance, part,index, gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);

                var newVisible = MutualExclusionResolver.ComputeVisibleAppearance(
                    _currentAppearance, gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);

                // 25개 파츠 전부 순회하지만 실제로 값이 다른 건 최대 6개(상호배제 대상)뿐.
                // newVisible은 이 루프가 시작되기 전에 이미 완전히 확정된 값이라,
                // 어떤 순서로 적용하든(서로를 참조하지 않으므로) 최종 결과는 항상 같다.
                foreach (PartType p in Enum.GetValues(typeof(PartType)))
                {
                    if (newVisible[p] != previousVisible[p])
                        await ReplacePartInstance(p, newVisible[p], gender);
                }
                _lastAppliedVisible = newVisible;
                ReapplyColors();
                OnAppearanceChanged();
            }
            finally
            {
                _appearanceLock.Release();
                _loadingParts.Remove(part);
            }
        }

        // 미러 쌍 전용 — 락 1번 + visible 계산 1번으로 두 파츠를 함께 반영 (CharacterCustomizeUI 전용, 결정 4)
        // SetPart와 로직은 동일하되, 로드 단계만 순차가 아니라 WhenAll로 병렬 처리해 체감 지연을 줄인다
        public async UniTask ReplacePartPair(PartType partA, PartType partB, int index)
        {
            if (_loadingParts.Contains(partA) || _loadingParts.Contains(partB)) return;

            _loadingParts.Add(partA);
            _loadingParts.Add(partB);
            await _appearanceLock.WaitAsync();
            try
            {
                var previousVisible = _lastAppliedVisible;
                var gender = _currentAppearance.Gender;
                _currentAppearance[partA] = index;
                _currentAppearance[partB] = index;
                RecordLastSelected(partA, index, gender);
                RecordLastSelected(partB, index, gender);

                MutualExclusionResolver.ApplyDirectSelectionRules(
                    ref _currentAppearance, partA, index, gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);
                MutualExclusionResolver.ApplyDirectSelectionRules(
                    ref _currentAppearance, partB, index, gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);

                var newVisible = MutualExclusionResolver.ComputeVisibleAppearance(
                        _currentAppearance, gender, _avatarPartKeyTable, _lastSelectedIndexByPartAndSubtype);

                // loadTasks에 집어넣고 동시에 돌림
                var loadTasks = new List<UniTask>();
                foreach (PartType p in Enum.GetValues(typeof(PartType)))
                {
                    if (newVisible[p] != previousVisible[p])
                        loadTasks.Add(ReplacePartInstance(p, newVisible[p], gender));
                }
                await UniTask.WhenAll(loadTasks);
                _lastAppliedVisible = newVisible;
                ReapplyColors();
                OnAppearanceChanged();
            }
            finally
            {
                _appearanceLock.Release();
                _loadingParts.Remove(partA);
                _loadingParts.Remove(partB);
            }
            
        }

        // 색 변경
        public void SetColor(ColorTarget target, Color color)
        {
            // SetColor는 한 번 호출에 하나의 ColorTarget만 처리
            _currentAppearance[target] = color;
            // prop 셰이더 코드 안의 프로퍼티 이름
            if (!ColorProps.TryGetValue(target, out var prop)) return;
            
            foreach (var instance in _activePartInstances.Values)
            {
                if (instance.Instance == null) continue;
                var smr = instance.Instance.GetComponent<SkinnedMeshRenderer>();
                if (smr != null)
                    smr.material.SetColor(prop, color);
            }
        }

        private void ReapplyColors()
        {
            foreach (var instance in _activePartInstances.Values)
            {
                if (instance.Instance != null)
                    ApplyColorsTo(instance.Instance);
            }
        }

        // 파츠 하나에 현재 색을 즉시 입힌다 (생성 직후 기본 색이 보이는 구간을 없앰)
        private void ApplyColorsTo(GameObject instance)
        {
            var smr = instance.GetComponent<SkinnedMeshRenderer>();
            if (smr == null) return;
            var mat = smr.material;   // 인스턴스 머티리얼을 한 번만 얻는다
            foreach(var kv in ColorProps)
                mat.SetColor(kv.Value, _currentAppearance[kv.Key]);
        }

        public CharacterAppearanceData GetCurrentAppearance() => _currentAppearance;
        #endregion

        #region 오버라이드 포인트
        protected virtual void OnAppearanceChanged() { }
        protected virtual void OnPartInstantiated(GameObject instance) { }
        #endregion

        #region 내부 구현
        private async UniTask InstantiatePart(PartType part, int index, Gender gender)
        {
            var candidates = _avatarPartKeyTable.GetCandidates(part, gender);
            if (index < 0 || index >= candidates.Count) // "인덱스가 리스트 안에 있냐"만 봄. 리스트 안의 항목이 빈 항목인지는 구분 못함
            {
                // -1(None)이 아닌데 인덱스 범위 초과면 경고
                if (index != -1) Debug.LogWarning($"[CustomizerBase] {part} 인덱스 범위 벗어남 (index={index}, count={candidates.Count})");
                return;
            }

            if (!candidates[index].RuntimeKeyIsValid()) // "인덱스는 유효하지만 내용물이 빈 참조"인 경우를 걸러냄
            {
                // 0번은 "맨몸/기본 상태" — 악세사리는 0번이 의도적으로 비어 있어 정상이다
                if (index != 0)
                    Debug.LogWarning($"[CustomizerBase] {part} candidates[{index}] RuntimeKey 유효하지 않음!");
                return;
            }

            try
            {
                var handle = Addressables.InstantiateAsync(candidates[index], _partRoot);
                var instance = await handle.ToUniTask();
                _activePartInstances[part] = new PartInstance(instance, handle);
                ApplyColorsTo(instance);

                OnPartInstantiated(instance);

                var smr = instance.GetComponent<SkinnedMeshRenderer>();
                var partBoneNames = instance.GetComponent<PartBoneNames>();

                if (smr != null && partBoneNames != null)
                    RemapBones(smr, partBoneNames);
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"[CustomizerBase] {part} InstantiateAsync 실패: {ex.Message}");
            }
        }

        // 인스턴스 하나를 해제하는 함수
        private void ReleaseInstance(PartType part, PartInstance old)
        {
            if (old.Handle.IsValid())
                    Addressables.ReleaseInstance(old.Handle); // 저장해 둔 핸들로 해제 — 오브젝트 파괴도 Addressables가 함
            else
            {
                Debug.LogWarning($"[ReleasePartInstance] 핸들 무효 → Destroy: {part} {old.Instance.name}");
                Destroy(old.Instance);                        // 핸들이 이미 없을 때만 안전망
            }
        }

        // "이 파츠는 사용자가 방금 이 인덱스로 직접 골랐다"는 사실을 기록해두는 함수.
        // 나중에 같은 subtype 안에서 하나를 자동으로 골라야 할 때(예: 헬멧 벗고 얼굴 되돌리기),
        // 아무거나 첫 번째를 고르지 않고 이 선택 기록을 먼저 확인해서 쓴다.
        // 이 기록은 오직 여기서만 바뀐다 — 계산만 하는 순수 함수들(ApplyDirectSelectionRules,
        // ComputeVisibleAppearance은 이 기록을 읽기만 하고 절대 고치지 않는다.
        private void RecordLastSelected(PartType part, int index, Gender gender)
        {
            var subtype = _avatarPartKeyTable.GetSubType(part, gender, index);
            _lastSelectedIndexByPartAndSubtype[(part, subtype)] = index;
        }

        // 딱 하나의 파츠만 교체하는 함수. 다른 파츠는 절대 안 건드린다.
        // 새 파츠가 뜰 때까지 옛 파츠를 화면에 남겨 두었다가, 뜬 뒤에 옛 파츠를 지워 빈 구간이 생기지 않게 한다.
        // 그래서 이 함수를 여러 번 연달아 불러도 서로 꼬이거나 겹칠 일이 없다.
        private async UniTask ReplacePartInstance(PartType part, int index, Gender gender)
        {
            bool hadOld = _activePartInstances.TryGetValue(part, out var old);
            if (hadOld) _activePartInstances.Remove(part);   // 장부에서만 빼고, 화면에는 새 파츠가 뜰 때까지 남겨 둔다

            await InstantiatePart(part, index, gender);      // 새 파츠가 장부에 들어감

            if (hadOld) ReleaseInstance(part, old);          // 새 파츠가 뜬 뒤에 옛 파츠를 지움
        }
        #endregion

        #region 본 관련
        private void EnsureBoneMap()
        {
            if (_boneMap.Count > 0) return;
            // 이 오브젝트 + 모든 자손에서 Transform 컴포넌트를 전부 긁어온다.
            // true = 비활성(SetActive false) 오브젝트도 포함
            // false = 활성된 것만 (기본값)
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
                _boneMap[t.name] = t;
        }

        private void RemapBones(SkinnedMeshRenderer smr, PartBoneNames partBoneNames)
        {
            var boneNames = partBoneNames.BoneNames;
            var bones = new Transform[boneNames.Length];
            for (int i = 0; i < boneNames.Length; i++)
                _boneMap.TryGetValue(boneNames[i], out bones[i]);
            smr.bones = bones;

            smr.updateWhenOffscreen = true; // 초기 바운즈 0으로 인한 SMR 컬링 방지

            string rootName = !string.IsNullOrEmpty(partBoneNames.RootBoneName)
                ? partBoneNames.RootBoneName
                : "Hips";

            if (_boneMap.TryGetValue(rootName, out var root))
                smr.rootBone = root;
        }
        #endregion
    }
}