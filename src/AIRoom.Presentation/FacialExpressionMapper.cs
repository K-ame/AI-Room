using System;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Pure facial timing and emotion mapping (performance-layer.md R-PF-11).
    /// The Unity player owns the VRM calls; everything that can be reasoned about without an
    /// avatar lives here so it can be tested. Nothing in this class allocates or reads a clock.
    /// </summary>
    public static class FacialExpressionMapper
    {
        /// <summary>How long a one-shot emote keeps the face before it relaxes to neutral.</summary>
        public const double EmoteHoldSeconds = 2.4;

        /// <summary>Expression strength when the plan step carries no intensity.</summary>
        public const double DefaultEmoteWeight = 0.85;

        /// <summary>Cross-fade time between two expressions, and between expression and neutral.</summary>
        public const double BlendSeconds = 0.18;

        public const double SpeakSecondsPerChar = 0.09;
        public const double SpeakMinSeconds = 1.2;
        public const double SpeakMaxSeconds = 3.5;

        public const double BlinkCloseSeconds = 0.07;
        public const double BlinkHoldSeconds = 0.03;
        public const double BlinkOpenSeconds = 0.10;

        public static double BlinkTotalSeconds
        {
            get { return BlinkCloseSeconds + BlinkHoldSeconds + BlinkOpenSeconds; }
        }

        /// <summary>
        /// Maps the free-text emotion of an emote step onto a canonical VRM expression preset.
        /// Unknown emotions return null: the player keeps the current face instead of guessing.
        /// </summary>
        public static string FromEmotion(string emotion)
        {
            if (string.IsNullOrWhiteSpace(emotion)) return null;
            switch (emotion.Trim().ToLowerInvariant())
            {
                case "happy":
                case "joy":
                case "cheerful":
                case "smile":
                case "excited":
                case "开心":
                case "高兴":
                case "快乐":
                case "愉快":
                    return FacialExpressions.Happy;
                case "angry":
                case "mad":
                case "annoyed":
                case "upset":
                case "生气":
                case "愤怒":
                case "不悦":
                    return FacialExpressions.Angry;
                case "sad":
                case "sorrow":
                case "down":
                case "lonely":
                case "难过":
                case "悲伤":
                case "失落":
                case "寂寞":
                    return FacialExpressions.Sad;
                case "relaxed":
                case "fun":
                case "calm":
                case "peaceful":
                case "content":
                case "轻松":
                case "放松":
                case "惬意":
                case "安心":
                    return FacialExpressions.Relaxed;
                case "surprised":
                case "shocked":
                case "amazed":
                case "惊讶":
                case "吃惊":
                case "惊喜":
                    return FacialExpressions.Surprised;
                case "neutral":
                case "plain":
                case "平静":
                case "中性":
                    return FacialExpressions.Neutral;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Normalizes a binding name: a canonical preset is lower-cased, any other name is a
        /// custom shape and keeps its authored spelling. Returns null for a blank name.
        /// </summary>
        public static string Canonical(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string trimmed = name.Trim();
            string lower = trimmed.ToLowerInvariant();
            foreach (string preset in FacialExpressions.Presets)
                if (string.Equals(preset, lower, StringComparison.Ordinal)) return preset;
            return trimmed;
        }

        /// <summary>How long the mouth moves for a say segment, from the text length.</summary>
        public static double SpeakSeconds(string text)
        {
            int length = string.IsNullOrWhiteSpace(text) ? 0 : text.Trim().Length;
            return Clamp(length * SpeakSecondsPerChar, SpeakMinSeconds, SpeakMaxSeconds);
        }

        /// <summary>
        /// Jaw opening over time, 0..1. Two out-of-phase sines give a speaking rhythm; the edges
        /// are enveloped so the mouth opens and closes instead of popping. No phonemes.
        /// </summary>
        public static double MouthWeight(double elapsed, double duration)
        {
            if (duration <= 0.0 || elapsed < 0.0 || elapsed >= duration) return 0.0;
            double envelope = Math.Min(Math.Min(elapsed / 0.12, (duration - elapsed) / 0.25), 1.0);
            if (envelope <= 0.0) return 0.0;
            double fast = 0.5 + 0.5 * Math.Sin(elapsed * 2.0 * Math.PI * 3.1);
            double slow = 0.6 + 0.4 * Math.Sin(elapsed * 2.0 * Math.PI * 0.7 + 0.9);
            return Clamp01((0.2 + 0.8 * fast * slow) * envelope);
        }

        /// <summary>Blink shape over <see cref="BlinkTotalSeconds"/>: close fast, hold, open slower.</summary>
        public static double BlinkWeight(double elapsed)
        {
            if (elapsed < 0.0 || elapsed >= BlinkTotalSeconds) return 0.0;
            if (elapsed < BlinkCloseSeconds) return elapsed / BlinkCloseSeconds;
            if (elapsed < BlinkCloseSeconds + BlinkHoldSeconds) return 1.0;
            return 1.0 - (elapsed - BlinkCloseSeconds - BlinkHoldSeconds) / BlinkOpenSeconds;
        }

        /// <summary>Deterministic pause before the next blink: 2.2 to 4.8 seconds.</summary>
        public static double BlinkInterval(int index)
        {
            return 2.2 + Hash01(index) * 2.6;
        }

        private static double Hash01(int value)
        {
            unchecked
            {
                uint x = (uint)value * 2654435761u;
                x ^= x >> 13;
                x *= 1274126177u;
                x ^= x >> 16;
                return (x & 0xFFFF) / 65535.0;
            }
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static double Clamp01(double value)
        {
            return Clamp(value, 0.0, 1.0);
        }
    }
}
