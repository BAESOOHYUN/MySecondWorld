using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace MySecondWorld.Combat.EditorTools
{
    // 수치 CSV (2026-12-12 전투 개편 7단계, 결정 D5). 원본은 SO이고, CSV는 숫자를 한꺼번에 고치는 도구다.
    // 게임이 실행 중에 읽지 않는다. 연출 숫자(이펙트 크기·위치 등)는 넣지 않는다.
    //   skills.csv     스킬·콤보 하나에 한 줄
    //   hits.csv       판정에 영향을 주는 타임라인 클립 하나에 한 줄 (타격·소환체·이동·구간·예고 장판…)
    //   characters.csv 행동 목록(캐릭터) 하나에 한 줄
    // 에셋은 Unity 고유번호(GUID)로 찾는다(이름은 읽기용). 빈칸은 "그대로 두기", 달라진 값만 되돌린다.
    public static class SkillCsvExchange
    {
        public const string SkillsFile = "skills.csv";
        public const string HitsFile = "hits.csv";
        public const string CharactersFile = "characters.csv";

        private const string IdKey = "id";
        private const string NameKey = "name";
        private const string PathKey = "path";
        private const string TypeKey = "type";
        private const string IdPrefix = "id-"; // 엑셀이 고유번호를 지수 표기 숫자로 바꾸지 않게

        // 열 하나 = CSV 머리글의 열쇠 + 읽기용 한글 + 직렬화 필드 이름
        private readonly struct Column
        {
            public readonly string Key, Label, Field;
            public Column(string key, string label, string field) { Key = key; Label = label; Field = field; }
            public string Header => $"{Label}({Key})";
        }

        private static readonly Column[] SkillColumns =
        {
            new("cooldown", "쿨타임", "_cooldown"),
            new("power", "위력", "_powerScale"),
            new("aimRange", "조준거리", "_aimRange"),
            new("aimRadius", "조준크기", "_aimRadius"),
            new("aimAngle", "부채꼴각도", "_aimAngle"),
            new("comboWindow", "콤보_다시누르는시간", "_comboWindow"),
            new("comboInterval", "콤보_가장빠른간격", "_minStepInterval"),
        };

        private static readonly Column[] HitColumns =
        {
            new("start", "시작시간", "_startTime"),
            new("duration", "길이", "_duration"),
            new("hitRadius", "옛효과_범위", "_hitRadius"),
            new("hitForward", "옛효과_앞거리", "_hitForward"),
            new("hitLevel", "맞는반응", "_hitLevel"),
            new("poise", "버티는힘깎기", "_poiseDamage"),
            new("armor", "버티는반응", "_resistUpTo"),
            new("moveDistance", "이동거리", "_distance"),
            new("speed", "속도", "_speed"),
            new("lifetime", "최대비행시간", "_lifetime"),
            new("sweep", "맞는폭", "_sweepRadius"),
            new("homing", "잡은적_따라가기", "_homingTurnRate"),
            new("skyCount", "떨어지는개수", "_skyCount"),
            new("skyDuration", "떨어지는시간", "_skyDuration"),
            new("bounce", "튕김횟수", "_bounceCount"),
            new("bounceRange", "튕김거리", "_bounceRange"),
            new("bounceFalloff", "튕길때피해", "_bounceFalloff"),
            new("radius", "끌기_범위", "_radius"),
            new("pullStop", "끌기_멈추는거리", "_stopDistance"),
            new("warn", "경고시간", "_warnTime"),
            new("length", "경고_길이", "_length"),
            new("angle", "경고_각도", "_angle"),
            // 판정 클립 (2026-12-12 구조 개편 R4). 효과는 클립 아래 '#2/0' 줄에 하나씩
            new("repeat", "반복횟수", "_repeatCount"),
            new("repeatInterval", "반복간격", "_repeatInterval"),
            new("judgeForward", "범위_앞으로", "_target._forward"),
            new("judgeRadius", "범위_크기", "_target._radius"),
            new("judgeAngle", "범위_부채꼴각도", "_target._angle"),
            new("judgeWidth", "범위_직선폭", "_target._width"),
            new("multiplier", "효과_몇배", "_multiplier"),
            new("level", "효과_맞는반응", "_level"),
            new("percent", "버프_몇퍼센트", "_percent"),
            new("interval", "지속_몇초마다", "_interval"),
        };

        private static readonly Column[] CharacterColumns =
        {
            new("basePower", "기본공격력", "_basePower"),
            new("maxPoise", "버티는힘", "_maxPoise"),
            new("poiseDelay", "버티는힘_회복시작(초)", "_poiseRegenDelay"),
            new("poiseRegen", "버티는힘_초당회복", "_poiseRegenPerSecond"),
            new("staggerImmunity", "휘청임_면역(초)", "_immunityAfterStagger"),
        };

        // ── 내보내기 ────────────────────────────────────────────

        // folder에 세 파일을 쓴다. 쓴 줄 수를 돌려준다 (엑셀이 한글을 알아보게 BOM 붙은 UTF-8)
        public static string Export(string folder)
        {
            Directory.CreateDirectory(folder);
            var skills = new List<string[]> { Header(new[] { IdKey, NameKey }, SkillColumns) };
            var hits = new List<string[]> { Header(new[] { IdKey, NameKey, PathKey, TypeKey }, HitColumns) };
            var characters = new List<string[]> { Header(new[] { IdKey, NameKey }, CharacterColumns) };

            foreach (var (guid, asset) in Assets<SlotSkill>())
            {
                var so = new SerializedObject(asset);
                skills.Add(new[] { IdPrefix + guid, asset.name }.Concat(SkillColumns.Select(c => Text(so.FindProperty(c.Field)))).ToArray());

                var timeline = so.FindProperty("_timeline");
                if (timeline == null) continue;
                foreach (var (path, clip) in Clips(timeline, ""))
                {
                    var row = new List<string> { IdPrefix + guid, asset.name, path, ClipLabel(clip) };
                    row.AddRange(HitColumns.Select(c => Text(clip.FindPropertyRelative(c.Field))));
                    hits.Add(row.ToArray());
                }
            }

            foreach (var (guid, asset) in Assets<ActionProfileSO>())
            {
                var so = new SerializedObject(asset);
                characters.Add(new[] { IdPrefix + guid, asset.name }.Concat(CharacterColumns.Select(c => Text(so.FindProperty(c.Field)))).ToArray());
            }

            Write(Path.Combine(folder, SkillsFile), skills);
            Write(Path.Combine(folder, HitsFile), hits);
            Write(Path.Combine(folder, CharactersFile), characters);
            return $"스킬·콤보 {skills.Count - 1}줄, 클립 {hits.Count - 1}줄, 캐릭터 {characters.Count - 1}줄";
        }

        // ── 가져오기 ────────────────────────────────────────────

        public sealed class ImportResult
        {
            public readonly List<string> Changes = new();  // 바뀌는(바뀐) 값
            public readonly List<string> Problems = new(); // 건너뛴 줄·칸과 이유
        }

        // folder의 CSV를 읽어 SO와 다른 값을 찾는다. apply가 false면 무엇이 바뀔지만 알려주고 에셋은 건드리지 않는다
        public static ImportResult Import(string folder, bool apply)
        {
            var result = new ImportResult();
            var objects = new Dictionary<string, SerializedObject>(); // 같은 에셋을 두 파일이 고쳐도 한 번에 저장
            Read(folder, SkillsFile, SkillColumns, false, objects, result);
            Read(folder, HitsFile, HitColumns, true, objects, result);
            Read(folder, CharactersFile, CharacterColumns, false, objects, result);

            if (apply && result.Changes.Count > 0)
            {
                Undo.SetCurrentGroupName("CSV 가져오기");
                foreach (var so in objects.Values)
                    if (so.ApplyModifiedProperties())
                    {
                        EditorUtility.SetDirty(so.targetObject);
                        AssetDatabase.SaveAssetIfDirty(so.targetObject);
                    }
            }
            return result;
        }

        // 파일 하나를 읽어 달라진 값을 SerializedObject에 적어 둔다 (저장은 Import가)
        private static void Read(string folder, string file, Column[] columns, bool isClipTable,
            Dictionary<string, SerializedObject> objects, ImportResult result)
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path)) { result.Problems.Add($"{file}: 파일 없음"); return; }

            var rows = Parse(File.ReadAllText(path, Encoding.UTF8));
            if (rows.Count == 0) return;
            var keys = rows[0].Select(Key).ToList();
            int idColumn = keys.IndexOf(IdKey);
            int pathColumn = keys.IndexOf(PathKey);
            int typeColumn = keys.IndexOf(TypeKey);
            if (idColumn < 0 || isClipTable && (pathColumn < 0 || typeColumn < 0))
            {
                result.Problems.Add($"{file}: 첫 줄에 (id)" + (isClipTable ? "·(path)·(type)" : "") + " 열이 없음");
                return;
            }

            for (int line = 1; line < rows.Count; line++)
            {
                var row = rows[line];
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                string where = $"{file} {line + 1}행";
                string Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";

                var id = Cell(idColumn);
                if (id.StartsWith(IdPrefix)) id = id.Substring(IdPrefix.Length);
                if (!objects.TryGetValue(id, out var so))
                {
                    var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(AssetDatabase.GUIDToAssetPath(id));
                    if (asset == null) { result.Problems.Add($"{where}: 이 번호에 맞는 파일이 없습니다"); continue; }
                    objects[id] = so = new SerializedObject(asset);
                }

                SerializedProperty clip = null;
                string owner = so.targetObject.name;
                if (isClipTable)
                {
                    clip = Find(so.FindProperty("_timeline"), Cell(pathColumn));
                    if (clip == null || Key(ClipLabel(clip)) != Key(Cell(typeColumn)))
                    {
                        result.Problems.Add($"{where}: {owner}의 {Cell(pathColumn)} 클립이 없거나 바뀌었습니다. 다시 내보낸 뒤 고치세요");
                        continue;
                    }
                    owner += " " + Cell(pathColumn);
                }

                foreach (var column in columns)
                {
                    var text = Cell(keys.IndexOf(column.Key));
                    if (text.Length == 0) continue;
                    var property = clip != null ? clip.FindPropertyRelative(column.Field) : so.FindProperty(column.Field);
                    if (property == null) { result.Problems.Add($"{where}: {column.Header}는 이 줄에는 없는 칸입니다"); continue; }

                    var before = Text(property);
                    if (!TrySet(property, text, column, out var error)) { result.Problems.Add($"{where} {column.Header}: {error}"); continue; }
                    var after = Text(property);
                    if (before != after) result.Changes.Add($"{owner} · {column.Label}: {before} → {after}");
                }
            }
        }

        // 글자를 필드 종류에 맞춰 넣는다. 못 읽거나 음수면 그대로 두고 이유를 알려준다
        private static bool TrySet(SerializedProperty property, string text, Column column, out string error)
        {
            error = null;
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float:
                    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) break;
                    if (number < 0f && column.Field is not ("_hitForward" or "_target._forward" or "_percent")) // 뒤쪽·내리기는 음수
                    { error = $"음수는 안 됨 ({text})"; return false; }
                    // 내보낸 글자(소수 4자리)와 같으면 손대지 않은 것
                    if (Format(number) != Format(property.floatValue)) property.floatValue = number;
                    return true;
                case SerializedPropertyType.Integer:
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) break;
                    if (whole < 0) { error = $"음수는 안 됨 ({text})"; return false; }
                    property.intValue = whole;
                    return true;
                case SerializedPropertyType.Enum:
                    int index = Array.FindIndex(property.enumNames, n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) { error = $"'{text}'는 없는 값 ({string.Join(" / ", property.enumNames)})"; return false; }
                    property.enumValueIndex = index;
                    return true;
            }
            error = $"숫자가 아님 ({text})";
            return false;
        }

        // ── 타임라인 훑기 ───────────────────────────────────────

        // 판정에 영향을 주는 클립과 그 위치(#2, 소환체·남는 효과 안쪽은 #2>5). 보여주기만 하는 것은 예고 장판만 넣는다
        private static IEnumerable<(string, SerializedProperty)> Clips(SerializedProperty list, string prefix)
        {
            for (int i = 0; i < list.arraySize; i++)
            {
                var element = list.GetArrayElementAtIndex(i);
                if (element.managedReferenceValue is not SkillClip clip) continue;
                string path = prefix.Length == 0 ? $"#{i}" : $"{prefix}>{i}";
                if (!clip.IsCosmetic || clip is TelegraphClip) yield return (path, element.Copy());

                if (clip is JudgeClip) // 판정 클립의 효과는 한 줄씩: #2/0
                {
                    var effects = element.FindPropertyRelative("_effects");
                    for (int e = 0; e < effects.arraySize; e++)
                        yield return ($"{path}/{e}", effects.GetArrayElementAtIndex(e).Copy());
                }

                var inner = Inner(element);
                if (inner == null) continue;
                foreach (var found in Clips(inner, path)) yield return found;
            }
        }

        // 소환체(맞은 뒤)·남는 효과가 품은 안쪽 타임라인. 없으면 null
        private static SerializedProperty Inner(SerializedProperty clip) =>
            clip.FindPropertyRelative("_onHit") ?? clip.FindPropertyRelative("_timeline");

        // "#2>5" 위치의 클립, "#2>5/1"이면 그 판정 클립의 1번 효과. 없으면 null
        private static SerializedProperty Find(SerializedProperty list, string path)
        {
            if (list == null || !path.StartsWith("#")) return null;
            int slash = path.IndexOf('/');
            if (slash >= 0)
            {
                var effects = Find(list, path.Substring(0, slash))?.FindPropertyRelative("_effects");
                return effects != null && int.TryParse(path.Substring(slash + 1), out var e) && e >= 0 && e < effects.arraySize
                    ? effects.GetArrayElementAtIndex(e) : null;
            }
            SerializedProperty element = null;
            foreach (var part in path.Substring(1).Split('>'))
            {
                if (element != null) list = Inner(element);
                if (list == null || !int.TryParse(part, out var i) || i < 0 || i >= list.arraySize) return null;
                element = list.GetArrayElementAtIndex(i);
            }
            return element;
        }

        // "타격(EffectClip)" — 한글은 읽기용, 괄호 안이 확인용
        private static string ClipLabel(SerializedProperty clip)
        {
            var type = clip.managedReferenceValue?.GetType();
            if (type == null) return "";
            var info = (SkillClipInfoAttribute)Attribute.GetCustomAttribute(type, typeof(SkillClipInfoAttribute));
            var name = info?.Name ?? (typeof(JudgeEffect).IsAssignableFrom(type) ? "효과_" + JudgeCards.NameOf(type) : type.Name);
            return $"{name}({type.Name})";
        }

        // ── CSV ────────────────────────────────────────────────

        // t 종류의 에셋을 이름순으로 (고유번호, 에셋)
        private static IEnumerable<(string, T)> Assets<T>() where T : ScriptableObject =>
            AssetDatabase.FindAssets($"t:{typeof(T).Name}")
                .Select(guid => (guid, AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid))))
                .Where(pair => pair.Item2 != null)
                .OrderBy(pair => pair.Item2.name, StringComparer.Ordinal);

        private static string[] Header(string[] fixedKeys, Column[] columns) =>
            fixedKeys.Select(k => $"({k})").Concat(columns.Select(c => c.Header)).ToArray();

        // 머리글·종류 칸에서 마지막 괄호 안 영문만 뽑는다. 엑셀이 다른 인코딩(CP949)으로 저장해 한글이 깨져도 남는다
        private static string Key(string cell)
        {
            int open = cell.LastIndexOf('(');
            int close = cell.LastIndexOf(')');
            return open >= 0 && close > open ? cell.Substring(open + 1, close - open - 1) : cell.Trim();
        }

        private static string Format(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);

        // 필드 값을 CSV 글자로. 그 줄에 없는 필드면 빈칸
        private static string Text(SerializedProperty property)
        {
            if (property == null) return "";
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float: return Format(property.floatValue);
                case SerializedPropertyType.Integer: return property.intValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.Enum: return property.enumNames[property.enumValueIndex];
                default: return "";
            }
        }

        private static void Write(string path, List<string[]> rows)
        {
            var text = new StringBuilder();
            foreach (var row in rows)
                text.Append(string.Join(",", row.Select(cell =>
                    cell.IndexOfAny(new[] { ',', '"', '\n' }) < 0 ? cell : "\"" + cell.Replace("\"", "\"\"") + "\""))).Append("\r\n");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        }

        // 따옴표로 감싼 칸(쉼표·줄바꿈 포함)까지 읽는다
        private static List<List<string>> Parse(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c != '"') cell.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
                else if (c == '\n')
                {
                    row.Add(cell.ToString()); cell.Clear();
                    rows.Add(row); row = new List<string>();
                }
                else if (c != '\r' && c != '﻿') cell.Append(c);
            }
            if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
            return rows;
        }
    }
}
