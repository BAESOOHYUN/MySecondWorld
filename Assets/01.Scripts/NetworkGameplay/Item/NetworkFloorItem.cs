using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Mirror;
using Cleverous.VaultInventory;
using Cleverous.VaultSystem;
using MySecondWorld.Inventory.Items;

namespace MySecondWorld.Network
{
    // NetworkBehaviour(NetworkMatch)는 Instantiate 이후 런타임에 AddComponent로 못 붙인다 —
    // NetworkIdentity.Awake()가 그 시점에 존재하는 NetworkBehaviour만 한 번 스캔해서 netIdentity를 채워주기 때문
    // (Assets/Plugins/Mirror/Core/NetworkIdentity.cs:297 InitializeNetworkBehaviours 참고, 재스캔 API는 internal이라 접근 불가).
    // 그래서 RequireComponent는 "런타임 동적 부착"이 아니라 "프리팹 에디터 작업 시 빠뜨리지 않게 하는 안전장치"로만 기능한다.
    [RequireComponent(typeof(SphereCollider))]
    [RequireComponent(typeof(NetworkMatch))]
    public class NetworkFloorItem : NetworkBehaviour
    {
        [SerializeField] private RootItem _item;
        [SerializeField] private int _stackSize = 1;
        [SerializeField] private float _pickupDelay = 1f; // 스폰 직후 이 시간(초) 동안은 못 주움 — 버리자마자 다시 줍히는 것 방지
        [SerializeField] private float _autoDestroyLifetime = 10f;
        [SyncVar] private int _itemDbKey;                      // 서버가 채워 클라에 보내는 아이템 번호 — 클라는 이걸로 모델을 찾는다
        [SerializeField] private Renderer _placeholderRenderer; // 모델이 없을 때 대신 보이는 기본 Sphere 렌더러
        [SerializeField] private float _maxModelSize = 0.6f;    // 모델 가장 긴 변의 최대 길이(m) — 이보다 크면 줄인다(단위가 잘못된 모델 안전장치)
        [SerializeField] private float _groundOffset = 0.02f;   // 모델 바닥면을 땅보다 살짝 띄우는 높이 — 땅과 겹쳐 깜빡이는 것 방지
        private GameObject _model;                              // 지금 붙어 있는 아이템 모델
        private bool _modelIsAddressable;                       // Addressables로 만든 모델인지 — 지우는 방법이 다르다
        private GameObject _mirrorPivot;                        // 짝 파츠의 반대쪽(거울 복사본)을 담는 빈 오브젝트 — 일반 Destroy로 지운다
        private const float PairGap = 0.05f;                    // 짝 파츠 두 개 사이 간격(m)

        // "이 바닥 아이템이 이미 누군가에게 지급됐는가"를 기억하는 스위치
        // _isPickedUp 플래그는 서버가 NetworkServer.Destroy 처리 전 네트워크 왕복 시간 동안
        // 중복 CmdPickup 호출이 들어와도 인벤토리에 '중복 지급되지 않도록' 막는 서버측 가드
        private bool _isPickedUp;
        private double _spawnServerTime;

        private void OnTriggerEnter(Collider other)
        {
            // identity.isLocalPlayer 체크로 '자기 자신의 플레이어가 닿았을 때'만 Command 호출
            if (!other.TryGetComponent(out NetworkIdentity identity) || !identity.isLocalPlayer) return;
            CmdPickup();
        }

        public override void OnStartServer()
        {
            base.OnStartServer();
            _spawnServerTime = NetworkTime.time; // 서버 기준 스폰 시각 기록(씬 배치든 런타임 Instantiate든 공통)

            // 스폰 메시지에 실려 가도록, 메시지 전송 전에 아이템 번호를 채운다
            if (_item != null)
                _itemDbKey = _item.GetDbKey();
            // n초 후 자동 소멸 타이머 가동 (서버 권위)
            if (_autoDestroyLifetime > 0f)
                DestroyAfterLifetimeAsync(_autoDestroyLifetime, destroyCancellationToken).Forget();
        }

        // 클라(Host 포함)에서 바닥 아이템이 생길 때 모델을 붙인다
        public override void OnStartClient()
        {
            base.OnStartClient();
            SpawnModelAsync(_itemDbKey).Forget();
        }

        // 클라에서 바닥 아이템이 사라지기 직전에 모델을 돌려준다
        public override void OnStopClient()
        {
            ReleaseModel();
            base.OnStopClient();
        }


        // 런타임 스폰(예: 버리기)으로 생성될 때 씬 배치와 달리 Inspector로 값을 못 넣으므로 코드로 채워줌
        public void Initialize(RootItem item, int stackSize)
        {
            _item = item;
            _stackSize = stackSize;
        }

        [Command(requiresAuthority = false)]
        private void CmdPickup(NetworkConnectionToClient sender = null)
        {
            // 아직 아무도 주워가지 않았다면 처리 시작
            if (_isPickedUp) return;
            if (_item == null) return;
            if (sender?.identity == null) return;
            if (NetworkTime.time - _spawnServerTime < _pickupDelay) return; // 방금 스폰됨 → 아직 못 주움

            // 호출자의 NetworkIdentity에서 Inventory 컴포넌트 찾기
            var inventory = sender.GetPlayerComponent<Cleverous.VaultInventory.Inventory>();
            if (inventory == null) return;

            // leftover = 요청한 개수 중 인벤토리에 못 들어간 수량
            int leftover = inventory.DoAdd(new RootItemStack(_item, _stackSize));
            
            // 못 들어간 게 있으면 아이템을 그대로 남겨둔다 (재시도 가능)
            if (leftover > 0) return;

            // 모두 들어갔으면 지급 완료 → 필드 아이템 제거
            _isPickedUp = true;
            NetworkServer.Destroy(gameObject);
            ServerPlayerPersistenceService.TrySaveImmediate(sender, "아이템 획득");
        }

        // n초 대기 후 아직 안 주워갔으면 서버에서 안전하게 파괴
        private async UniTaskVoid DestroyAfterLifetimeAsync(float lifetime, System.Threading.CancellationToken ct)
        {
            await UniTask.Delay(System.TimeSpan.FromSeconds(lifetime), cancellationToken: ct);
            // 아직 아무도 안 주워갔고 오브젝트가 살아있으면 서버에서 파괴
            if (!_isPickedUp && gameObject != null)
            {
                NetworkServer.Destroy(gameObject);
            }
        }

        #region 헬퍼
        // 무기 모델에 콜라이더가 있으면 플레이어가 지나가다 막히므로 제거해줘야 함.

        // 모델에 딸린 콜라이더를 끈다 — 켜져 있으면 플레이어 통행을 막는다
        private static void DisableModelColliders(GameObject model)
        {
            foreach (var col in model.GetComponentsInChildren<Collider>())
                col.enabled = false;
        }

        // 모델에 딸린 모든 렌더러의 월드 경계 상자를 하나로 합친다. 렌더러가 없으면 false
        private static bool TryGetModelBounds(GameObject model, out Bounds bounds)
        {
            bounds = default;
            var renderers = model.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return false;

            bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);
            return true;
        }

        // 모델의 가장 얇은 방향이 위를 향하게 90° 돌려 바닥에 눕힌다 (병·포션류는 ArrangeModel에서 제외)
        // 예: 도끼는 날의 넓은 면이 바닥에 닿고, 창은 자루가 바닥에 눕는다. 이미 가장 얇은 쪽이 위(Y)면 그대로 둔다
        private static void LayFlat(GameObject model)
        {
            if (!TryGetModelBounds(model, out var b)) return;
            Vector3 s = b.size;

            Quaternion turn;
            if (s.x <= s.y && s.x <= s.z)
                turn = Quaternion.Euler(0f, 0f, 90f);   // X가 가장 얇음 → Z축으로 돌려 X를 위로
            else if (s.z <= s.y)
                turn = Quaternion.Euler(-90f, 0f, 0f);  // Z가 가장 얇음 → X축 -90°로 앞면(+Z)을 위로 (+90°면 상의·하의가 엎드려 누움, 2026-12-11)
            else
                return;                                 // Y가 가장 얇음 → 이미 누워 있음

            model.transform.rotation = turn * model.transform.rotation;
        }

        // 가장 긴 변이 _maxModelSize보다 크면 그 길이에 맞게 비율을 유지하며 줄인다 (작은 모델은 키우지 않음)
        private void FitModelSize(GameObject model)
        {
            if (!TryGetModelBounds(model, out var b)) return;
            float longest = Mathf.Max(b.size.x, b.size.y, b.size.z);
            if (longest > _maxModelSize)
                model.transform.localScale *= _maxModelSize / longest;
        }

        // 모델 가로 중심을 FloorItem 위치에 맞추고, 바닥면이 땅(FloorItem 높이 = 버린 플레이어 발밑) 위에 오게 올린다
        private void AlignModelToGround(GameObject model)
        {
            if (!TryGetModelBounds(model, out var b)) return;
            Vector3 floor = transform.position;
            var offset = new Vector3(floor.x - b.center.x, floor.y + _groundOffset - b.min.y, floor.z - b.center.z);
            model.transform.position += offset;
        }

        // 세워 둘 모델 이름 조각 — 병·포션류는 눕히면 어색해서 예외 (2026-12-11 사용자 결정)
        // 쟁반·접시·치즈처럼 원래 납작한 것은 LayFlat이 알아서 그대로 두므로 여기 넣을 필요 없음
        private static readonly string[] UprightModelKeywords = { "Potion", "Bottle", "Vial", "Jar" };

        // 모델(프리팹) 이름에 병·포션류 키워드가 들어 있으면 true — 눕히지 않고 세워 둔다
        private static bool IsUprightModel(GameObject model)
        {
            foreach (var keyword in UprightModelKeywords)
                if (model.name.Contains(keyword)) return true;
            return false;
        }

        // 짝 파츠별 바닥 자세. Static 파츠는 캐릭터 T자세 기준(손: 손바닥 아래·손가락 ±X, 다리: Y로 서 있고 발끝 +Z,
        // 어깨: 덮개 위)으로 만들어져 있어, 공통 규칙(LayFlat) 대신 파츠별로 놓는다 (2026-12-11 사용자 결정)
        private enum PairPose
        {
            Default,  // 공통 규칙: 가장 얇은 면 아래 + 짧은 가로축으로 11자 (하완·상완·팔꿈치 등)
            Hand,     // 손등이 위, 두 손 손가락이 같은 방향, 엄지는 안쪽 (안 돌림, Z로 나란히)
            Leg,      // 신발장에 놓은 것처럼 밑창 아래로 선 채 나란히 (안 돌림, X로 나란히)
            Knee,     // 둥근 덮개가 하늘 (앞(+Z)을 보던 면을 X축 -90°로 위로, X로 나란히)
            Shoulder, // 덮개가 위, 흘러내리는 쪽이 바깥 (안 돌림, X로 좌우 대칭)
        }

        // 짝 파츠 모델 이름으로 자세를 고른다 (Chr_HandLeft_…, Chr_LegRight_…, Chr_ShoulderAttachLeft_…)
        private static PairPose GetPairPose(GameObject model)
        {
            string n = model.name;
            if (n.StartsWith("Chr_Hand")) return PairPose.Hand;
            if (n.StartsWith("Chr_Leg")) return PairPose.Leg;
            if (n.StartsWith("Chr_KneeAttach")) return PairPose.Knee;
            if (n.StartsWith("Chr_ShoulderAttach")) return PairPose.Shoulder;
            return PairPose.Default;
        }

        // 자세에 맞게 돌리고 → 크기를 줄이고 → 바닥에 붙인다 (돌리기·크기가 바닥 위치에 영향을 주므로 이 순서)
        private void ArrangeModel(GameObject model, PairPose pose)
        {
            switch (pose)
            {
                case PairPose.Knee:
                    // 원래 앞(+Z)을 보던 둥근 면이 위(+Y)로 가게 X축 -90° — 둥근 면이 바닥을 향하면 +90°로 바꿀 것
                    model.transform.rotation = Quaternion.Euler(-90f, 0f, 0f) * model.transform.rotation;
                    break;
                case PairPose.Hand:
                case PairPose.Leg:
                case PairPose.Shoulder:
                    break; // 원래 자세가 이미 원하는 모습
                default:
                    if (!IsUprightModel(model)) LayFlat(model);
                    break;
            }
            FitModelSize(model);
            AlignModelToGround(model);
        }

        // 좌우 짝이 있는 옷 파츠 모델인지 — Static 파츠 이름(Chr_HandLeft_…, Chr_ShoulderAttachRight_… 등)으로 판단.
        // 가방 아이템 1개를 입으면 좌우가 함께 장착되므로(MirroredPartPairs) 바닥에도 한 쌍으로 보여 준다 (2026-12-11 사용자 결정)
        private static bool IsMirroredPartModel(GameObject model)
        {
            string n = model.name;
            return n.StartsWith("Chr_") && (n.Contains("Left") || n.Contains("Right"));
        }

        // 원본을 한 가로축 방향으로 비켜 놓고, 그 복사본을 그 축으로 반전(크기 -1)한 피벗 아래에 둬 반대쪽에 거울상으로 놓는다.
        // 기본은 짧은 가로축으로 나란히 — 팔처럼 긴 파츠가 일자(— —)가 아니라 11자(‖)로 보인다 (2026-12-11 사용자 결정).
        // 손은 Z(손가락 방향 유지), 다리·무릎·어깨는 X(몸에 붙은 좌우 그대로)로 고정.
        // Synty 좌우 파츠는 서로 거울상이라 반대쪽 모델을 따로 불러오지 않는다
        private void CreateMirrorPair(GameObject model, PairPose pose)
        {
            if (!TryGetModelBounds(model, out var b)) return;

            bool sideBySideOnX = pose switch
            {
                PairPose.Hand => false,
                PairPose.Leg or PairPose.Knee or PairPose.Shoulder => true,
                _ => b.size.x <= b.size.z,               // X가 짧으면 X로 나란히, 아니면 Z로 나란히
            };
            Vector3 dir = sideBySideOnX ? transform.right : transform.forward;
            // 손: T자세라 좌우 손 모두 엄지가 앞(+Z)을 본다. 원본을 -Z로 비켜야 원본 엄지가 +Z(복사본 쪽)를 봐
            // 두 엄지가 안쪽을 향한다 (+Z로 비키면 엄지가 바깥을 봄, 2026-12-11 사용자 결정)
            if (pose == PairPose.Hand) dir = -dir;
            // 어깨: 몸에 붙은 좌우 그대로 놓아야 덮개가 흘러내리는 쪽이 바깥을 본다 — 왼쪽 파츠는 -X(몸 왼쪽), 오른쪽 파츠는 +X로 비킨다
            // (반대로 놓으면 흘러내리는 쪽이 안쪽으로 마주봄, 2026-12-11 사용자 결정)
            if (pose == PairPose.Shoulder && model.name.Contains("Left")) dir = -dir;
            float halfWidth = sideBySideOnX ? b.extents.x : b.extents.z;
            model.transform.position += dir * (halfWidth + PairGap * 0.5f);

            _mirrorPivot = new GameObject("MirrorPair");
            _mirrorPivot.transform.SetParent(transform, false);
            _mirrorPivot.transform.localScale = sideBySideOnX ? new Vector3(-1f, 1f, 1f) : new Vector3(1f, 1f, -1f);

            // 부모 기준 로컬 자세를 그대로 복사 → 반전 피벗 아래라 위치·모양이 X로 뒤집힌다
            var copy = Instantiate(model, _mirrorPivot.transform, false);
            DisableModelColliders(copy);
        }

        // 만든 모델의 자세·크기·위치를 맞추고(짝 파츠면 한 쌍으로), 기억하고, 콜라이더를 끄고, 대신 보이던 Sphere를 숨긴다
        private void AttachModel(GameObject model, bool isAddressable)
        {
            bool isPair = IsMirroredPartModel(model);
            var pose = isPair ? GetPairPose(model) : PairPose.Default;
            ArrangeModel(model, pose);
            if (isPair) CreateMirrorPair(model, pose);
            _model = model;
            _modelIsAddressable = isAddressable;
            DisableModelColliders(model);
            if (_placeholderRenderer != null) _placeholderRenderer.enabled = false;
        }

        // 붙어 있는 모델을 만든 방법에 맞게 지운다
        // (Addressables는 ReleaseInstance, 로컬은 Destroy)
        // Addressables로 만든 모델을 Destroy로만 지우면 번들 참조 수가 줄지 않아 메모리가 새므로 ReleaseInstance해줘야 함
        private void ReleaseModel()
        {
            if (_mirrorPivot != null)
            {
                Destroy(_mirrorPivot);   // 거울 복사본은 Addressables 인스턴스가 아닌 일반 복제라 Destroy
                _mirrorPivot = null;
            }
            if (_model == null) return;
            if (_modelIsAddressable) Addressables.ReleaseInstance(_model);
            else Destroy(_model);
            _model = null;
        }

        // 모델 생성
        // 아이템 번호로 모델을 찾아 자식으로 만든다. 모델이 없는 아이템이면 Sphere가 그대로 보인다
        // 원격 번들을 받는 동안 아이템이 주워질 수 있으니, 다 불러온 뒤에 이 오브젝트가 살아 있는지 다시 확인
        private async UniTaskVoid SpawnModelAsync(int dbKey)
        {
            if (Vault.Get(dbKey) is not RootItem item) return;

            // 모델이 있는 아이템이면, 불러오는 동안 Sphere가 비치지 않게 먼저 숨긴다
            if (item.HasArtPrefab && _placeholderRenderer != null)
                _placeholderRenderer.enabled = false;

            if (item.ArtPrefab != null) // 로컬 아이템일때
            {
                AttachModel(Instantiate(item.ArtPrefab, transform), false);
            }
            else if (item.RemoteArtPrefab != null && item.RemoteArtPrefab.RuntimeKeyIsValid()) // 에셋번들 아이템일때
            {
                GameObject instance;
                try
                {
                    instance = await Addressables.InstantiateAsync(item.RemoteArtPrefab, transform).ToUniTask();
                }
                catch (System.Exception e)
                {
                    // 등록 누락·다운로드 실패 — 안 보이는 아이템이 남지 않게 Sphere를 다시 켠다
                    Debug.LogWarning($"[FloorItem] '{item.name}' 원격 모델 로드 실패 → Sphere로 표시: {e.Message}");
                    if (this != null && _placeholderRenderer != null) _placeholderRenderer.enabled = true;
                    return;
                }

                // 불러오는 사이에 주워졌거나 사라졌으면 방금 만든 모델을 바로 돌려준다
                if (this == null)
                {
                    Addressables.ReleaseInstance(instance);
                    return;
                }
                AttachModel(instance, true);
            }
        }

        #endregion
    }
}