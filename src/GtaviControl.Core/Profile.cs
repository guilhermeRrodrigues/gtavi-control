using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GtaviControl.Core;

// ---------------------------------------------------------------------------
// Modelo JSON do perfil (editável pelo usuário)
// ---------------------------------------------------------------------------

public sealed class ProfileDto
{
    public string Name { get; set; } = "GTA VI";
    public int Version { get; set; } = 1;
    /// <summary>Tecla global que liga/desliga o mapeamento.</summary>
    public string ToggleKey { get; set; } = "F12";
    /// <summary>Duração do "toque" gerado por cada clique da roda do mouse.</summary>
    public int WheelPulseMs { get; set; } = 40;
    public MouseSettings Mouse { get; set; } = new();
    public List<ContextDto> Contexts { get; set; } = new();
    public List<TransitionDto> Transitions { get; set; } = new();
    public Dictionary<string, List<MacroStepDto>> Macros { get; set; } = new();
}

public sealed class ContextDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"rightStick" (padrão), "leftStick" ou "none".</summary>
    public string Mouse { get; set; } = "rightStick";
    public List<BindingDto> Bindings { get; set; } = new();
}

public sealed class BindingDto
{
    public string Key { get; set; } = "";
    /// <summary>button | trigger | stick | stickScale | macro</summary>
    public string Type { get; set; } = "button";
    public string? Buttons { get; set; }
    /// <summary>"left" ou "right" (para type=trigger).</summary>
    public string? Trigger { get; set; }
    public int? Value { get; set; }
    /// <summary>"left" ou "right" (para type=stick).</summary>
    public string? Stick { get; set; }
    public float? X { get; set; }
    public float? Y { get; set; }
    /// <summary>Multiplicador do analógico esquerdo digital (type=stickScale), ex.: 0.4 para andar.</summary>
    public float? Scale { get; set; }
    public string? Macro { get; set; }
    /// <summary>Só vale enquanto esta tecla estiver segurada.</summary>
    public string? When { get; set; }
    /// <summary>Não vale enquanto esta tecla estiver segurada.</summary>
    public string? Unless { get; set; }
    /// <summary>Enquanto segurada, o mouse vira posição absoluta no analógico (roda de armas).</summary>
    public bool Radial { get; set; }
    public string? Note { get; set; }

    public BindingDto Clone() => (BindingDto)MemberwiseClone();
}

public sealed class TransitionDto
{
    /// <summary>Id do contexto de origem, ou "*" para qualquer um.</summary>
    public string From { get; set; } = "*";
    public string Key { get; set; } = "";
    /// <summary>"press" ou "release".</summary>
    public string On { get; set; } = "press";
    public string To { get; set; } = "";
    /// <summary>Tempo mínimo desde a última troca de contexto (evita trocas duplas).</summary>
    public int CooldownMs { get; set; }
}

public sealed class MacroStepDto
{
    public string? Buttons { get; set; }
    public int Ms { get; set; } = 50;
}

public sealed class MouseSettings
{
    /// <summary>Multiplicador horizontal.</summary>
    public float SensitivityX { get; set; } = 1.0f;
    /// <summary>Multiplicador vertical.</summary>
    public float SensitivityY { get; set; } = 1.0f;
    /// <summary>Deflexão mínima enviada assim que o mouse se move (compensa a zona morta do jogo). 0–0.9.</summary>
    public float AntiDeadzone { get; set; } = 0.22f;
    /// <summary>Expoente da curva. 1 = linear.</summary>
    public float Exponent { get; set; } = 1.0f;
    /// <summary>Janela (ms) usada para medir a velocidade do mouse. Menor = mais imediato, maior = mais estável.</summary>
    public float WindowMs { get; set; } = 6f;
    /// <summary>Velocidade do mouse (contagens/ms, já multiplicada pela sensibilidade) que vira deflexão máxima.</summary>
    public float FullScaleCountsPerMs { get; set; } = 8f;
    public bool InvertY { get; set; }
    /// <summary>Sensibilidade do mouse na roda de armas (modo radial).</summary>
    public float RadialSensitivity { get; set; } = 1.0f;

    public MouseSettings Clone() => (MouseSettings)MemberwiseClone();
}

// ---------------------------------------------------------------------------
// Serialização
// ---------------------------------------------------------------------------

public static class ProfileSerializer
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ProfileDto Deserialize(string json) =>
        JsonSerializer.Deserialize<ProfileDto>(json, Options) ?? throw new ProfileException(["Perfil vazio."]);

    public static string Serialize(ProfileDto profile) => JsonSerializer.Serialize(profile, Options);

    public static string DefaultProfileJson()
    {
        using var s = typeof(ProfileSerializer).Assembly.GetManifestResourceStream("GtaviControl.Core.gtavi-default.json")
                      ?? throw new InvalidOperationException("Perfil padrão não embutido.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static ProfileDto LoadDefault() => Deserialize(DefaultProfileJson());
}

public sealed class ProfileException(IReadOnlyList<string> errors)
    : Exception("Perfil inválido:\n" + string.Join("\n", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

// ---------------------------------------------------------------------------
// Perfil compilado (estruturas planas para avaliação sem alocação)
// ---------------------------------------------------------------------------

public enum BindingKind : byte { Button, Trigger, Stick, StickScale, Macro }
public enum MouseTarget : byte { None, LeftStick, RightStick }

public readonly struct CompiledBinding
{
    public readonly BindingKind Kind;
    public readonly PadButtons Buttons;
    public readonly bool LeftSide;     // trigger/stick: esquerdo?
    public readonly byte Value;        // trigger
    public readonly float X, Y;        // stick
    public readonly float Scale;       // stickScale
    public readonly int MacroIndex;
    public readonly int WhenKey;       // -1 = sem condição
    public readonly int UnlessKey;     // -1 = sem condição
    public readonly bool Radial;

    public CompiledBinding(BindingKind kind, PadButtons buttons, bool leftSide, byte value, float x, float y,
        float scale, int macroIndex, int whenKey, int unlessKey, bool radial)
    {
        Kind = kind; Buttons = buttons; LeftSide = leftSide; Value = value; X = x; Y = y;
        Scale = scale; MacroIndex = macroIndex; WhenKey = whenKey; UnlessKey = unlessKey; Radial = radial;
    }
}

public sealed class CompiledContext
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required MouseTarget Mouse { get; init; }
    /// <summary>Bindings indexados pelo código da tecla (array vazio compartilhado quando não há).</summary>
    public required CompiledBinding[][] ByKey { get; init; }
    public required bool[] Mapped { get; init; }
}

public readonly struct CompiledTransition
{
    public readonly int From; // -1 = qualquer
    public readonly int Key;
    public readonly bool OnRelease;
    public readonly int To;
    public readonly long CooldownTicks;

    public CompiledTransition(int from, int key, bool onRelease, int to, long cooldownTicks)
    {
        From = from; Key = key; OnRelease = onRelease; To = to; CooldownTicks = cooldownTicks;
    }
}

public sealed class CompiledMacro
{
    public required string Name { get; init; }
    public required PadButtons[] Buttons { get; init; }
    public required long[] DurationTicks { get; init; }
}

public sealed class CompiledProfile
{
    public required ProfileDto Source { get; init; }
    public required int ToggleKey { get; init; }
    public required long WheelPulseTicks { get; init; }
    public required CompiledContext[] Contexts { get; init; }
    public required CompiledTransition[] Transitions { get; init; }
    public required CompiledMacro[] Macros { get; init; }
    /// <summary>Teclas que disparam transições, por contexto (usado na supressão de teclas).</summary>
    public required bool[][] TransitionKeys { get; init; }

    public static long MsToTicks(double ms) => (long)(ms * Stopwatch.Frequency / 1000.0);

    public int IndexOfContext(string id)
    {
        for (int i = 0; i < Contexts.Length; i++)
            if (string.Equals(Contexts[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public bool IsMapped(int contextIndex, int key) =>
        (uint)key < InputKeys.Count && (Contexts[contextIndex].Mapped[key] || TransitionKeys[contextIndex][key]);

    public static CompiledProfile Compile(ProfileDto dto)
    {
        var errors = new List<string>();
        var empty = Array.Empty<CompiledBinding>();

        if (dto.Contexts.Count == 0) errors.Add("O perfil precisa de pelo menos um contexto.");

        // Macros
        var macroNames = dto.Macros.Keys.ToList();
        var macros = new List<CompiledMacro>();
        foreach (var name in macroNames)
        {
            var steps = dto.Macros[name] ?? new();
            var btns = new PadButtons[steps.Count];
            var durs = new long[steps.Count];
            for (int i = 0; i < steps.Count; i++)
            {
                if (!PadButtonNames.TryParse(steps[i].Buttons, out btns[i], out var bad))
                    errors.Add($"Macro '{name}', passo {i + 1}: botão desconhecido '{bad}'.");
                if (steps[i].Ms <= 0 || steps[i].Ms > 10_000)
                    errors.Add($"Macro '{name}', passo {i + 1}: ms deve estar entre 1 e 10000.");
                durs[i] = MsToTicks(Math.Max(1, steps[i].Ms));
            }
            if (steps.Count == 0) errors.Add($"Macro '{name}' não tem passos.");
            macros.Add(new CompiledMacro { Name = name, Buttons = btns, DurationTicks = durs });
        }

        int KeyOrError(string? keyName, string where)
        {
            if (InputKeys.TryParse(keyName, out var k)) return k;
            errors.Add($"{where}: tecla desconhecida '{keyName}'.");
            return -1;
        }

        // Contextos
        var contexts = new List<CompiledContext>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in dto.Contexts)
        {
            if (string.IsNullOrWhiteSpace(c.Id)) { errors.Add("Contexto sem id."); continue; }
            if (!ids.Add(c.Id)) errors.Add($"Contexto duplicado '{c.Id}'.");

            var mouse = (c.Mouse ?? "rightStick").ToLowerInvariant() switch
            {
                "rightstick" or "right" => MouseTarget.RightStick,
                "leftstick" or "left" => MouseTarget.LeftStick,
                "none" => MouseTarget.None,
                _ => (MouseTarget)255,
            };
            if ((byte)mouse == 255) { errors.Add($"Contexto '{c.Id}': mouse deve ser rightStick, leftStick ou none."); mouse = MouseTarget.RightStick; }

            var lists = new List<CompiledBinding>?[InputKeys.Count];
            for (int bi = 0; bi < c.Bindings.Count; bi++)
            {
                var b = c.Bindings[bi];
                var where = $"Contexto '{c.Id}', bind {bi + 1} ({b.Key})";
                int key = KeyOrError(b.Key, where);
                int when = -1, unless = -1;
                if (!string.IsNullOrWhiteSpace(b.When)) when = KeyOrError(b.When, where + " [when]");
                if (!string.IsNullOrWhiteSpace(b.Unless)) unless = KeyOrError(b.Unless, where + " [unless]");

                PadButtons buttons = PadButtons.None;
                BindingKind kind;
                bool left = false;
                byte value = 255;
                float x = 0, y = 0, scale = 1;
                int macro = -1;

                switch ((b.Type ?? "").Trim().ToLowerInvariant())
                {
                    case "button":
                        kind = BindingKind.Button;
                        if (!PadButtonNames.TryParse(b.Buttons, out buttons, out var bad)) errors.Add($"{where}: botão desconhecido '{bad}'.");
                        else if (buttons == PadButtons.None) errors.Add($"{where}: informe 'buttons'.");
                        break;
                    case "trigger":
                        kind = BindingKind.Trigger;
                        left = ParseSide(b.Trigger, where, errors);
                        value = (byte)Math.Clamp(b.Value ?? 255, 0, 255);
                        if (!string.IsNullOrWhiteSpace(b.Buttons) && PadButtonNames.TryParse(b.Buttons, out var extra, out _)) buttons = extra;
                        break;
                    case "stick":
                        kind = BindingKind.Stick;
                        left = ParseSide(b.Stick, where, errors);
                        x = Math.Clamp(b.X ?? 0, -1, 1);
                        y = Math.Clamp(b.Y ?? 0, -1, 1);
                        if (x == 0 && y == 0) errors.Add($"{where}: informe x e/ou y (-1 a 1).");
                        break;
                    case "stickscale":
                        kind = BindingKind.StickScale;
                        scale = Math.Clamp(b.Scale ?? 0.4f, 0f, 1f);
                        break;
                    case "macro":
                        kind = BindingKind.Macro;
                        macro = b.Macro is null ? -1 : macroNames.FindIndex(n => string.Equals(n, b.Macro, StringComparison.OrdinalIgnoreCase));
                        if (macro < 0) errors.Add($"{where}: macro '{b.Macro}' não existe.");
                        break;
                    default:
                        errors.Add($"{where}: tipo '{b.Type}' inválido (use button, trigger, stick, stickScale ou macro).");
                        continue;
                }
                if (key < 0) continue;
                (lists[key] ??= new()).Add(new CompiledBinding(kind, buttons, left, value, x, y, scale, macro, when, unless, b.Radial));
            }

            var byKey = new CompiledBinding[InputKeys.Count][];
            var mapped = new bool[InputKeys.Count];
            for (int k = 0; k < byKey.Length; k++)
            {
                byKey[k] = lists[k] is { Count: > 0 } l ? l.ToArray() : empty;
                mapped[k] = byKey[k].Length > 0;
            }
            contexts.Add(new CompiledContext { Id = c.Id, Name = string.IsNullOrWhiteSpace(c.Name) ? c.Id : c.Name, Mouse = mouse, ByKey = byKey, Mapped = mapped });
        }

        int CtxIndex(string id) => contexts.FindIndex(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

        // Transições
        var transitions = new List<CompiledTransition>();
        foreach (var t in dto.Transitions)
        {
            var where = $"Transição {t.From}->{t.To} ({t.Key})";
            int key = KeyOrError(t.Key, where);
            int from = t.From is null or "*" ? -1 : CtxIndex(t.From);
            if (t.From is not (null or "*") && from < 0) errors.Add($"{where}: contexto de origem '{t.From}' não existe.");
            int to = CtxIndex(t.To);
            if (to < 0) errors.Add($"{where}: contexto de destino '{t.To}' não existe.");
            bool onRelease = (t.On ?? "press").Equals("release", StringComparison.OrdinalIgnoreCase);
            if (!onRelease && !(t.On ?? "press").Equals("press", StringComparison.OrdinalIgnoreCase))
                errors.Add($"{where}: 'on' deve ser press ou release.");
            if (key >= 0 && to >= 0) transitions.Add(new CompiledTransition(from, key, onRelease, to, MsToTicks(Math.Max(0, t.CooldownMs))));
        }

        int toggle = KeyOrError(dto.ToggleKey, "toggleKey");

        if (errors.Count > 0) throw new ProfileException(errors);

        var transitionKeys = new bool[contexts.Count][];
        for (int c = 0; c < contexts.Count; c++)
        {
            transitionKeys[c] = new bool[InputKeys.Count];
            foreach (var t in transitions)
                if (t.From < 0 || t.From == c) transitionKeys[c][t.Key] = true;
        }

        return new CompiledProfile
        {
            Source = dto,
            ToggleKey = toggle,
            WheelPulseTicks = MsToTicks(Math.Clamp(dto.WheelPulseMs, 10, 500)),
            Contexts = contexts.ToArray(),
            Transitions = transitions.ToArray(),
            Macros = macros.ToArray(),
            TransitionKeys = transitionKeys,
        };
    }

    private static bool ParseSide(string? side, string where, List<string> errors)
    {
        switch ((side ?? "").Trim().ToLowerInvariant())
        {
            case "left": case "l": case "esquerdo": return true;
            case "right": case "r": case "direito": return false;
            default:
                errors.Add($"{where}: lado deve ser 'left' ou 'right'.");
                return false;
        }
    }
}
