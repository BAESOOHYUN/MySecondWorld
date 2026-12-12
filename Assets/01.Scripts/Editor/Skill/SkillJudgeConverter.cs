using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace MySecondWorld.Combat.EditorTools
{
    // 옛 타격 클립(EffectClip) → 판정 클립(JudgeClip) 자동 변환 (2026-12-12 스킬 구조 개편 R2).
    // 시험 스킬 폴더만 바꾼다(본게임 옛 스킬은 그대로). 게임 결과가 달라지지 않게 그대로 옮기고, 애매한 것은 알려만 준다.
    // 한 번 쓰고 R5에서 지운다.
    public static class SkillJudgeConverter
    {
        private const string Folder = "Assets/06.ScriptableObject/Skill/Sandbox";
        private const float DefaultCastRadius = 3f;
        // 소환체 안 '맞은 적만' 판정의 영역 반지름: 맞은 적의 중심이 맞은 자리에서 이 안이면 된다
        private const float DirectRadius = 3f;

        // ── 변환 ────────────────────────────────────────────────

        // apply가 false면 바뀔 내용만 알려주고 에셋은 건드리지 않는다
        public static string Run(bool apply)
        {
            var radii = CastRadiusBySkill();
            var lines = new List<string>();
            var notes = new SortedSet<string>(StringComparer.Ordinal);
            var later = new SortedSet<string>(StringComparer.Ordinal);    // 판정 시점이 바뀌는 스킬
            var locked = new SortedSet<string>(StringComparer.Ordinal);   // 1명 근접: 고른 타겟 우선이 되는 스킬
            int clips = 0, skills = 0;

            foreach (var skill in Skills())
            {
                var so = new SerializedObject(skill);
                float castRadius = RadiusFor(skill, radii, notes);
                bool moved = false; // 앞 클립이 후보 목록을 새로 뽑았는가
                int changed = Walk(so.FindProperty("_timeline"), "#", false, (property, old, path, inProjectile) =>
                {
                    var judge = Build(old, skill, inProjectile, castRadius, out var summary, out var note);
                    if (judge == null) { notes.Add($"{skill.name} {path}: {note} — 그대로 둠"); return false; }
                    if (note != null) notes.Add($"{skill.name} {path}: {note}");
                    lines.Add($"{skill.name} {path}: {summary}");
                    if (old.Basis == HitBasis.AimPoint && !inProjectile)
                    {
                        if (old.StartTime > 0f || path.Contains(">")) later.Add(skill.name);
                        if (moved) notes.Add($"{skill.name} {path}: 예전엔 앞 클립이 다시 뽑은 후보를 맞혔음 — 이제 조준 영역");
                    }
                    else if (old.Basis != HitBasis.AimPoint) moved = true;
                    if (old.Basis == HitBasis.CasterFront && Get<TargetSelectorSO>(old, "_targetSelector") is SingleTargetSelectorSO)
                        locked.Add(skill.name);
                    property.managedReferenceValue = judge;
                    return true;
                });
                if (changed == 0) continue;
                clips += changed;
                skills++;
                if (!apply) continue;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(skill);
                AssetDatabase.SaveAssetIfDirty(skill);
            }

            var text = new StringBuilder($"{(apply ? "바꿈" : "바뀔 것")}: 스킬 {skills}개, 옛 효과 클립 {clips}개\n");
            foreach (var line in lines) text.AppendLine(line);
            if (later.Count > 0)
                text.AppendLine($"--- 판정 시점이 바뀜 (시전 순간 있던 적 → 그 시각에 영역 안의 적) {later.Count}개: {string.Join(", ", later)}");
            if (locked.Count > 0)
                text.AppendLine($"--- 1명 근접이 고른 타겟을 우선함 (전에는 범위 안 아무나) {locked.Count}개: {string.Join(", ", locked)}");
            text.AppendLine($"--- 확인할 것 {notes.Count}개");
            foreach (var note in notes) text.AppendLine(note);
            return text.ToString();
        }

        // 타격 클립 하나를 같은 결과를 내는 판정 클립으로. 못 옮기면 null (note에 이유)
        private static JudgeClip Build(EffectClip old, SkillDefinition skill, bool inProjectile, float castRadius,
            out string summary, out string note)
        {
            summary = note = null;
            var selector = Get<TargetSelectorSO>(old, "_targetSelector");
            var effects = Get<SkillEffectSO[]>(old, "_effects");
            if (selector == null || effects == null) { note = "타겟팅·효과가 비어 있음"; return null; }
            if (selector is not (SingleTargetSelectorSO or CircleAoESelectorSO)) { note = $"모르는 타겟팅 {selector.GetType().Name}"; return null; }
            var unknown = effects.FirstOrDefault(e => e != null && e is not (DamageEffectSO or SplashDamageEffectSO));
            if (unknown != null) { note = $"모르는 효과 {unknown.GetType().Name}"; return null; }

            var basis = old.Basis;
            var center = JudgeCenter.Caster;
            var count = selector is SingleTargetSelectorSO ? JudgeCount.One : JudgeCount.All;
            float forward = 0f, radius = old.HitRadius;
            bool useAim = false, exclude = false;
            switch (basis)
            {
                case HitBasis.CasterFront: forward = old.HitForward; break;
                case HitBasis.AroundCaster: exclude = true; break;
                case HitBasis.AlongAim: center = JudgeCenter.AlongAim; forward = old.HitForward; exclude = true; break;
                case HitBasis.AroundEpicenter: center = JudgeCenter.Point; break;
                case HitBasis.AimPoint:
                    center = JudgeCenter.Point;
                    if (inProjectile) { count = JudgeCount.DirectOnly; radius = DirectRadius; }
                    else if (skill.AimShape == SkillAimShape.Ground) { useAim = true; radius = skill.AimRadius; }
                    else
                    {
                        radius = castRadius;
                        if (skill.AimShape is SkillAimShape.Direction or SkillAimShape.Fan)
                            note = $"조준 표시는 {(skill.AimShape == SkillAimShape.Fan ? "부채꼴" : "직선")}인데 판정은 조준 끝의 원 {radius}m — 그대로 옮김";
                    }
                    break;
            }

            var target = new JudgeTarget();
            Set(target, "_center", center);
            Set(target, "_forward", forward);
            Set(target, "_shape", JudgeShape.Circle);
            Set(target, "_useAimSize", useAim);
            Set(target, "_radius", radius);
            Set(target, "_count", count);
            Set(target, "_excludeAlreadyHit", exclude);

            var list = new List<JudgeEffect>();
            var words = new List<string>();
            foreach (var effect in effects)
            {
                if (effect == null) continue;
                var damage = new JudgeDamage();
                Set(damage, "_falloff", effect is SplashDamageEffectSO);
                list.Add(damage);
                words.Add(effect is SplashDamageEffectSO ? "피해(감쇠)" : "피해");
            }
            var level = Get<HitLevel>(old, "_hitLevel");
            var poise = Get<float>(old, "_poiseDamage");
            if (level != HitLevel.None || poise > 0f)
            {
                var stagger = new JudgeStagger();
                Set(stagger, "_level", level);
                Set(stagger, "_poiseDamage", poise);
                list.Add(stagger);
                words.Add($"경직 {level} {poise}");
            }

            var judge = new JudgeClip();
            Set(judge, "_startTime", old.StartTime);
            Set(judge, "_target", target);
            Set(judge, "_effects", list);
            Set(judge, "_feel", Get<Feel.HitFeelOptions>(old, "_feel"));

            var where = center switch
            {
                JudgeCenter.Caster => forward > 0f ? $"나(앞 {forward}m)" : "나 둘레",
                JudgeCenter.AlongAim => $"조준 방향 {forward}m",
                _ => inProjectile && count == JudgeCount.DirectOnly ? "맞은 자리" : "조준점",
            };
            var who = count == JudgeCount.All ? "전부" : count == JudgeCount.One ? "1명" : "맞은 적만";
            summary = $"{where} 원 {(useAim ? "조준 크기" : radius + "m")} · {who}{(exclude ? " · 맞은 적 제외" : "")} · {string.Join(", ", words)}";
            return judge;
        }

        // 타임라인(과 소환체·남는 효과 안쪽)의 타격 클립마다 visit을 부른다. 바꾼 개수를 돌려준다
        private static int Walk(SerializedProperty list, string prefix, bool inProjectile,
            Func<SerializedProperty, EffectClip, string, bool, bool> visit)
        {
            int count = 0;
            for (int i = 0; i < list.arraySize; i++)
            {
                var element = list.GetArrayElementAtIndex(i);
                var path = prefix + i;
                if (element.managedReferenceValue is EffectClip old)
                {
                    if (visit(element, old, path, inProjectile)) count++;
                    continue;
                }
                var onHit = element.FindPropertyRelative("_onHit");
                if (onHit != null) count += Walk(onHit, path + ">", true, visit);
                var linger = element.FindPropertyRelative("_timeline");
                if (linger != null) count += Walk(linger, path + ">", inProjectile, visit);
            }
            return count;
        }

        private static IEnumerable<SkillDefinition> Skills() =>
            AssetDatabase.FindAssets("t:SkillDefinition", new[] { Folder })
                .Select(g => AssetDatabase.LoadAssetAtPath<SkillDefinition>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(s => s != null)
                .OrderBy(s => s.name, StringComparer.Ordinal);

        // 스킬마다 그 스킬을 쓰는 행동 목록들의 '후보 찾는 반경' (콤보·모으기 단계 포함)
        private static Dictionary<SkillDefinition, SortedSet<float>> CastRadiusBySkill()
        {
            var result = new Dictionary<SkillDefinition, SortedSet<float>>();
            foreach (var guid in AssetDatabase.FindAssets("t:ActionProfileSO", new[] { Folder }))
            {
                var profile = AssetDatabase.LoadAssetAtPath<ActionProfileSO>(AssetDatabase.GUIDToAssetPath(guid));
                var pending = new Stack<UnityEngine.Object>();
                pending.Push(profile);
                while (pending.Count > 0)
                {
                    var it = new SerializedObject(pending.Pop()).GetIterator();
                    while (it.Next(true))
                    {
                        if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                        if (it.objectReferenceValue is ComboDefinition combo) pending.Push(combo);
                        if (it.objectReferenceValue is not SkillDefinition skill) continue;
                        if (!result.TryGetValue(skill, out var set)) result[skill] = set = new SortedSet<float>();
                        set.Add(profile.CastRadius);
                    }
                }
            }
            return result;
        }

        private static float RadiusFor(SkillDefinition skill, Dictionary<SkillDefinition, SortedSet<float>> radii, ISet<string> notes)
        {
            if (!radii.TryGetValue(skill, out var set)) return DefaultCastRadius;
            if (set.Count > 1) notes.Add($"{skill.name}: 쓰는 캐릭터마다 후보 반경이 다름({string.Join("/", set)}m) — 큰 값으로 옮김");
            return set.Max;
        }

        // ── 옛·새 결과 비교 (Play 중) ───────────────────────────

        // 적을 정해진 자리에 세워 두고, 타격 클립과 변환한 판정 클립을 같은 조건에서 한 번씩 실행해 누가 얼마나 깎였는지 비교한다.
        // 에셋은 바꾸지 않는다. caster: 서버의 플레이어 캐릭터
        public static string Compare(GameObject caster)
        {
            if (!Application.isPlaying) return "Play 중에만";
            var layers = (LayerMask)LayerMask.GetMask("Monster");
            var enemies = UnityEngine.Object.FindObjectsByType<Health>(FindObjectsSortMode.InstanceID)
                .Where(h => (layers.value & (1 << h.gameObject.layer)) != 0).ToList();
            var spots = new[]
            {
                new Vector3(0f, 0f, 1.4f), new Vector3(0f, 0f, 3.2f), new Vector3(0f, 0f, 5.2f), new Vector3(1.6f, 0f, 2f),
                new Vector3(-2.6f, 0f, 2f), new Vector3(0f, 0f, -2f), new Vector3(4f, 0f, 4f), new Vector3(0f, 0f, 8f),
            };
            var home = caster.transform.position;
            void Arrange()
            {
                caster.transform.SetPositionAndRotation(home, Quaternion.identity);
                for (int i = 0; i < enemies.Count; i++)
                {
                    var position = home + (i < spots.Length ? spots[i] : new Vector3(30f + i, 0f, 0f));
                    if (enemies[i].TryGetComponent(out UnityEngine.AI.NavMeshAgent agent) && agent.enabled) agent.Warp(position);
                    else enemies[i].transform.position = position;
                    enemies[i].ReviveFull();
                }
                Physics.SyncTransforms();
            }
            float[] Damage(SkillClip clip, SkillContext ctx)
            {
                var before = enemies.Select(e => e.CurrentHP).ToArray();
                clip.Execute(ctx);
                return enemies.Select((e, i) => before[i] - e.CurrentHP).ToArray();
            }
            string Show(float[] damage) => string.Join(" ", damage.Select((d, i) => d > 0f ? $"{i}:{d:0.#}" : null).Where(s => s != null));

            var radii = CastRadiusBySkill();
            var notes = new SortedSet<string>();
            var result = new StringBuilder();
            int same = 0, different = 0, hitSomething = 0;
            foreach (var skill in Skills())
            {
                var so = new SerializedObject(skill);
                float castRadius = RadiusFor(skill, radii, notes);
                Walk(so.FindProperty("_timeline"), "#", false, (property, old, path, inProjectile) =>
                {
                    var judge = Build(old, skill, inProjectile, castRadius, out _, out _);
                    if (judge == null) return false;
                    // 조준 지점 셋(앞 2m, 앞 5m, 비스듬) × 타겟 고름/안 고름
                    foreach (var offset in new[] { spots[0] + new Vector3(0f, 0f, 0.6f), spots[2], spots[3] })
                    foreach (bool locked in new[] { true, false })
                    {
                        var aim = home + offset;
                        float[] Once(SkillClip clip)
                        {
                            Arrange();
                            float radius = SkillAim.HitRadius(skill, castRadius);
                            var preferred = locked
                                ? enemies.OrderBy(e => (e.transform.position - aim).sqrMagnitude).First().transform
                                : null;
                            IReadOnlyList<IDamageable> candidates = SphereAttackResolver.QueryCandidates(caster, aim, radius, layers, preferred);
                            if (inProjectile) // 소환체 안: 맞은 적 하나
                                candidates = preferred != null ? new[] { preferred.GetComponent<IDamageable>() } : Array.Empty<IDamageable>();
                            var ctx = new SkillContext(caster, candidates, 10f)
                            {
                                Target = preferred, TargetLayers = layers, IsJudge = true, Skill = skill,
                            };
                            ctx.SetEpicenter(aim, inProjectile ? 0.15f : radius);
                            return Damage(clip, ctx);
                        }
                        var a = Once(old);
                        var b = Once(judge);
                        if (a.Any(d => d > 0f)) hitSomething++;
                        if (a.SequenceEqual(b)) same++;
                        else
                        {
                            different++;
                            if (different <= 25)
                                result.AppendLine($"{skill.name} {path} 조준{offset} 타겟{(locked ? "O" : "X")}: 옛 [{Show(a)}] 새 [{Show(b)}]");
                        }
                    }
                    return false;
                });
            }
            Arrange();
            return $"적 {enemies.Count}명, 비교 {same + different}번(옛 것이 뭔가 맞힌 경우 {hitSomething}번): 같음 {same}, 다름 {different}\n" + result;
        }

        // ── 비공개 필드 읽고 쓰기 ───────────────────────────────

        private static FieldInfo Field(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var field = t.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }
            throw new MissingFieldException(type.Name, name);
        }

        private static T Get<T>(object source, string name) => (T)Field(source.GetType(), name).GetValue(source);

        private static void Set(object target, string name, object value) => Field(target.GetType(), name).SetValue(target, value);
    }
}
