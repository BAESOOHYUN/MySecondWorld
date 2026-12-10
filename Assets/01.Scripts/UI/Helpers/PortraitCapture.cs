using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using MySecondWorld.Combat;

namespace MySecondWorld.UI
{
    // 초상화 전용 카메라 1개를 재사용한다. 상시 렌더 금지 — 필요한 시점(스폰/장비 변경 등)에만 Capture() 호출.
    // 다른 스크립트(CompanionHUDController 등)의 OnEnable보다 Instance가 먼저 세팅되도록 강제
    [DefaultExecutionOrder(-100)]
    public class PortraitCapture : MonoBehaviour
    {
        public static PortraitCapture Instance { get; private set; }

        [SerializeField] private Camera _camera;
        [SerializeField] private float _fieldOfView = 25f;
        [SerializeField] private string _portraitLayerName = "PreviewCharacter";       // 찍는 순간만 대상을 옮겨 둘 레이어
        [SerializeField] private Color _background = new Color(0.15f, 0.18f, 0.25f);   // 초상화 뒤 단색 배경
        [SerializeField] private float _headCenterOffset = 0.1f;                       // 머리 뼈(목 쪽 밑동)에서 얼굴 가운데까지 올리는 높이
        [SerializeField] private Light _fillLight; // 초상화 전용 보조광 (Culling Mask = PreviewCharacter). 찍는 순간에만 켠다
        private int _portraitLayer;                                                    // 위 이름의 레이어 번호 (없으면 -1)
        private readonly List<(GameObject go, int layer)> _savedLayers = new();        // 찍기 전 원래 레이어 기억
        private readonly List<(SkinnedMeshRenderer smr, bool force)> _savedSkinning = new(); // 찍기 전 스키닝 재계산 설정 기억
        private readonly List<Light> _disabledLights = new();                            // 찍는 동안 꺼 둔 월드 조명 (다시 켤 목록) ─ 이펙트 조명이 비치는 것을 막음
        private readonly List<(Renderer r, LightProbeUsage usage)> _savedProbes = new(); // 찍기 전 라이트 프로브 사용 방식 기억 ─ 미리 구워 둔 주변 밝기: 자리마다 다른 은은한 빛


        private void Awake()
        {
            Instance = this;
            if (_camera == null) _camera = GetComponent<Camera>();
            _camera.enabled = false;
            _camera.fieldOfView = _fieldOfView;

            //카메라가 Portrait만 보고, 배경은 단색으로
            _portraitLayer = LayerMask.NameToLayer(_portraitLayerName);
            if (_portraitLayer < 0)
                Debug.LogError($"[PortraitCapture] '{_portraitLayerName}' 레이어가 없다 — Tags and Layers에 추가하라. 배경까지 찍힌다");
            else
                _camera.cullingMask = 1 << _portraitLayer;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = _background;

            if (_fillLight != null) _fillLight.enabled = false; // 평소엔 꺼 둔다 (커스터마이즈 화면 캐릭터에 안 비치게)
        }

        public void Capture(Transform subject, RenderTexture destination, float faceHeight, float distance)
        {
            if (subject == null || destination == null) return;
            // 찍는 순간만 선 자세로 계산하고(나), 그 안에서 대상만 따로 찍는다(격리)
            if (subject.TryGetComponent(out ActorCombatVisual visual))
                visual.RenderInStandingPose(() => CaptureIsolated(subject, destination, faceHeight, distance));
            else
                CaptureIsolated(subject, destination, faceHeight, distance);
        }

        // 대상의 렌더러를 전부 Portrait 레이어로 옮기고, 원래 레이어를 하나하나 기억해 둔다
        private void MoveToPortraitLayer(Transform subject)
        {
            _savedLayers.Clear();
            _savedProbes.Clear();
            _savedSkinning.Clear();

            foreach (Renderer r in subject.GetComponentsInChildren<Renderer>(true))
            {
                _savedLayers.Add((r.gameObject, r.gameObject.layer));
                r.gameObject.layer = _portraitLayer;

                // 라이트 프로브 대신 씬 환경광을 받게 한다 — 접속 직후 프로브가 준비 전이면 어둡게 찍힌다
                _savedProbes.Add((r, r.lightProbeUsage));
                r.lightProbeUsage = LightProbeUsage.Off;

                // 메시 모양은 한 프레임에 한 번만 계산된다 → 찍는 동안은 그릴 때 다시 계산하게 해서 '선 자세'가 찍히게 한다
                if (r is SkinnedMeshRenderer smr)
                {
                    _savedSkinning.Add((smr, smr.forceMatrixRecalculationPerRender));
                    smr.forceMatrixRecalculationPerRender = true;
                }
            }
        }

        // 기억해 둔 원래 레이어로 되돌린다
        private void RestoreLayers()
        {
            foreach (var (go, layer) in _savedLayers)
                if (go != null) go.layer = layer;
            foreach (var (r, usage) in _savedProbes)
                if (r != null) r.lightProbeUsage = usage;
            foreach (var (smr, force) in _savedSkinning)
                if (smr != null) smr.forceMatrixRecalculationPerRender = force;
            _savedSkinning.Clear();
            _savedLayers.Clear();
        }

        // 얼굴 가운데 위치: 사람형 모델이면 머리 뼈 + 오프셋, 아니면 발밑에서 faceHeight만큼 위
        private Vector3 FindFacePosition(Transform subject, float faceHeight)
        {
            Animator animator = subject.GetComponentInChildren<Animator>();
            Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            return head != null ? head.position + Vector3.up * _headCenterOffset
                                : subject.position + Vector3.up * faceHeight;
        }

        // 카메라를 얼굴 정면에 놓고 한 장 그린다 (선 자세가 계산된 뒤에 불려야 머리 위치가 맞다)
        private void PlaceAndRender(Transform subject, RenderTexture destination, float faceHeight, float distance)
        {
            Vector3 facePos = FindFacePosition(subject, faceHeight);
            _camera.transform.position = facePos + subject.forward * distance;
            _camera.transform.LookAt(facePos);
            RenderTo(destination);
        }

        // 찍는 동안만 대상을 Portrait 레이어로 옮겨, 배경·주변 캐릭터 없이 대상만 찍는다
        private void CaptureIsolated(Transform subject, RenderTexture destination, float faceHeight, float distance)
        {
            if (_portraitLayer < 0) { PlaceAndRender(subject, destination, faceHeight, distance); return; }

            MoveToPortraitLayer(subject);
            try { PlaceAndRender(subject, destination, faceHeight, distance); }
            finally { RestoreLayers(); } // 찍다가 에러가 나도 레이어는 반드시 되돌린다
        }

        // 보조광을 뺀 켜진 조명(태양·이펙트·횃불)을 전부 끄고 목록에 적어 둔다 — 어디서 찍어도 같은 밝기
        private void DisableWorldLights()
        {
            _disabledLights.Clear();
            foreach (Light light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (light == _fillLight || !light.enabled) continue;
                light.enabled = false;
                _disabledLights.Add(light);
            }
        }

        // 꺼 둔 조명을 다시 켠다
        private void RestoreWorldLights()
        {
            foreach (Light light in _disabledLights)
                if (light != null) light.enabled = true;
            _disabledLights.Clear();
        }

        // 초상화 카메라로 destination에 한 장 그린다. 그리는 동안만 월드 조명을 끄고 보조광을 켠다
        private void RenderTo(RenderTexture destination)
        {
            DisableWorldLights();
            if (_fillLight != null) _fillLight.enabled = true;
            try
            {
                _camera.targetTexture = destination;
                _camera.Render();
                _camera.targetTexture = null;
            }
            finally // 찍다가 에러가 나도 조명은 반드시 되돌린다
            {
                if (_fillLight != null) _fillLight.enabled = false;
                RestoreWorldLights();
            }
        }
    }
}