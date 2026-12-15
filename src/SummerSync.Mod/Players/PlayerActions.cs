using System;
using System.Globalization;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Players;
using UnityEngine;

namespace SummerSync.Unity.Players
{
    /// <summary>
    /// What the local player does with their hands that the others see on them: drinking, smoking, peeing; and the game's
    /// own things for it (what is drunk from, the cigarette, the breath of smoke, the stream and its sound), which the
    /// others' copies are given (<see cref="ActivityPose"/>).
    ///
    /// What is assumed about the game (dump of 2026-10-14 and the game on 2026-10-15; docs/GAME_NOTES.md, "Tomar, fumar y
    /// mear"): under the player's eyes ("FPSCamera/FPSCamera"), "Drink" has the machine "Drink", which while the player
    /// drinks sets the global "PlayerDrinkOn" and switches on "Drink/Hand" and, under it, what is drunk from
    /// ("BeerBottle", "HandJuice/JuiceCan"…); "Smoking" is switched on only while the player smokes, and its machine
    /// "Start" draws on the cigarette in "Inhale" and breathes the smoke out in "Outhale" (from "BreathSmoke"); under the
    /// camera ("FPSCamera"), "Piss/Fluid" is switched on only while the player pees (machine "Logic"), its own "Fluid"
    /// the stream, and "PLAYER/PeeSound" is its sound. For the middle finger the game switches on "MiddleFinger" under the
    /// eyes and plays the clip "middlefinger" on its "Pivot", which holds the hand ("hand": a forearm "Armature/Bone", the
    /// wrist "Bone_001" under it and the fingers under that, already shaped).
    /// </summary>
    internal sealed class PlayerActions
    {
        /// <summary>
        /// What can be drunk from, under "Drink/Hand"; the detail of <see cref="PlayerActivity.Drinking"/> is the place
        /// here plus one. Never reordered: it is what the other games read.
        /// </summary>
        public static readonly string[] Drinks =
        {
            "BeerBottle", "BoozeBottle", "SpiritBottle", "ShotGlass", "MilkGlass", "Coffee", "CoffeeGranny", "HandJuice/JuiceCan", "HandMilk/Milk",
            "HandCoffeeHome/CoffeeHome",
        };

        private const string EyesPath = "Pivot/AnimPivot/Camera/FPSCamera/FPSCamera";
        private const string DrinkHandPath = "Drink/Hand";
        private const string SmokingPath = "Smoking";
        private const string CigaretteName = "Cigarette";
        private const string BreathPath = "Smoking/BreathSmoke";
        private const string StreamPath = "Piss/Fluid";
        private const string StreamEmitterPath = "Piss/Fluid/Fluid";
        private const string PeeSoundPath = "PeeSound";
        private const string SmokingMachine = "Start";
        private const string FingerPivotPath = "MiddleFinger/Pivot";
        private const string FingerHandName = "hand";
        private const string FingerClip = "middlefinger";
        private const float FingerSecondsUnknown = 1.5f;

        // The hand's clips that bring a drink up to the mouth and back (machine "Drink"): they move and turn only the hand,
        // which holds the drinks. The cups and the shot glass get the shorter one, the same move tipped less.
        private const string DrinkClip = "drink_rotate";
        private const string ShortDrinkClip = "drink_rotate_short";
        private static readonly string[] ShortDrinks = { "ShotGlass", "MilkGlass", "Coffee", "CoffeeGranny" };
        private const float SampleStep = 0.05f;
        private static readonly float[] DefaultAlphas = { 1f, 1f, 0.5f, 0.25f, 0f };

        // The states of "Start" with the cigarette at the lips, and with the smoke going out.
        private static readonly string[] Drawing = { "Anim 2", "Explosion?", "Gasoline nozzle", "Inhale" };
        private static readonly string[] Breathing = { "Anim 3", "Outhale", "Stop smoke", "Anim 4", "Explosion? 2", "Gasoline nozzle 2", "Outhale 2", "Stop smoke 2" };

        private static PlayerActions current;

        private readonly Transform drinkHand;
        private readonly Transform[] drinks;
        private readonly GameObject smoking;
        private readonly PlayMakerFSM smokingMachine;
        private readonly GameObject stream;
        private readonly FsmBool drinkOn;

        // For each drink, from the eyes: how the game turns it at the mouth and when the hand is down. Read once from the
        // game's own clip.
        private readonly Quaternion[] drinkTurn;
        private readonly Quaternion[] drinkRest;

        // And, in its own coordinates, the middle of the side of it that is up with the hand down: where it is drunk from
        // (the neck of a bottle, the rim of a cup).
        private readonly Vector3[] drinkLips;
        private string drinkPoseProblem;

        private PlayerActions(Transform player)
        {
            Transform eyes = player.Find(EyesPath);
            Transform camera = eyes == null ? null : eyes.parent;
            drinkHand = eyes == null ? null : eyes.Find(DrinkHandPath);
            drinks = new Transform[Drinks.Length];
            for (int i = 0; i < Drinks.Length; i++)
            {
                drinks[i] = drinkHand == null ? null : drinkHand.Find(Drinks[i]);
            }

            Transform smokingAt = eyes == null ? null : eyes.Find(SmokingPath);
            smoking = smokingAt == null ? null : smokingAt.gameObject;
            smokingMachine = smokingAt == null ? null : World.DoorSync.FindMachine(smokingAt, SmokingMachine);
            Cigarette = smokingAt == null ? null : FindBelow(smokingAt, CigaretteName);
            Transform breath = eyes == null ? null : eyes.Find(BreathPath);
            Breath = breath == null ? null : breath.GetComponent<ParticleEmitter>();
            BreathTurn = breath == null ? Quaternion.identity : Quaternion.Inverse(eyes.rotation) * breath.rotation;
            Transform streamAt = camera == null ? null : camera.Find(StreamPath);
            stream = streamAt == null ? null : streamAt.gameObject;
            Transform emitter = camera == null ? null : camera.Find(StreamEmitterPath);
            Stream = emitter == null ? null : emitter.GetComponent<ParticleEmitter>();
            CaptureStreamDefaults(Stream);
            TintPeeRed(Stream);
            StreamTurn = emitter == null ? Quaternion.identity : Quaternion.Inverse(camera.rotation) * emitter.rotation;
            Transform sound = player.Find(PeeSoundPath);
            PeeSound = sound == null ? null : sound.GetComponent<AudioSource>();
            drinkOn = FsmVariables.GlobalVariables.FindFsmBool("PlayerDrinkOn");
            Transform fingerPivot = eyes == null ? null : eyes.Find(FingerPivotPath);
            FingerHand = fingerPivot == null ? null : fingerPivot.Find(FingerHandName);
            Animation fingerClips = fingerPivot == null ? null : fingerPivot.GetComponent<Animation>();
            AnimationState finger = fingerClips == null ? null : fingerClips[FingerClip];
            FingerSeconds = finger == null || finger.length < 0.3f ? FingerSecondsUnknown : finger.length;
            drinkTurn = new Quaternion[Drinks.Length];
            drinkRest = new Quaternion[Drinks.Length];
            drinkLips = new Vector3[Drinks.Length];
            ReadDrinkPose(eyes);
        }

        /// <summary>The local player's, once found in this world; null before, or once it is gone.</summary>
        public static PlayerActions Current
        {
            get { return current != null && current.Alive ? current : null; }
        }

        /// <summary>The cigarette in the hand that smokes, to be copied; null if the game has none.</summary>
        public Transform Cigarette { get; private set; }

        /// <summary>The smoke breathed out, to be copied, and how it is turned from where the player looks.</summary>
        public ParticleEmitter Breath { get; private set; }

        public Quaternion BreathTurn { get; private set; }

        /// <summary>The stream, to be copied, and how it is turned from where the player looks (it runs along its -Y).</summary>
        public ParticleEmitter Stream { get; private set; }

        public Quaternion StreamTurn { get; private set; }

        public AudioSource PeeSound { get; private set; }

        public float BaseMinEnergy { get; private set; }

        public float BaseMaxEnergy { get; private set; }

        public float BaseMinSize { get; private set; }

        public float BaseMaxSize { get; private set; }

        public Vector3 BaseLocalVelocity { get; private set; }

        public Vector3 BaseWorldVelocity { get; private set; }

        public float BaseMaxParticleSize { get; private set; }

        public int BaseUvAnimationXTile { get; private set; }

        public int BaseUvAnimationYTile { get; private set; }

        public float BaseUvAnimationCycles { get; private set; }

        public Texture BaseTexture { get; private set; }

        public float BaseTintAlpha { get; private set; }

        public float[] BaseAlphas { get; private set; }

        /// <summary>The hand that shows the middle finger, to be copied; null if the game has none.</summary>
        public Transform FingerHand { get; private set; }

        /// <summary>For how long the game holds that hand up.</summary>
        public float FingerSeconds { get; private set; }

        // Unity's null check is also true for a destroyed object.
        private bool Alive
        {
            get { return drinkHand != null || smoking != null || stream != null; }
        }

        private void CaptureStreamDefaults(ParticleEmitter emitter)
        {
            BaseMinEnergy = 2f;
            BaseMaxEnergy = 2f;
            BaseMinSize = 0.015f;
            BaseMaxSize = 0.015f;
            BaseLocalVelocity = new Vector3(0f, -8f, 0f);
            BaseWorldVelocity = Vector3.zero;
            BaseMaxParticleSize = 0.3f;
            BaseUvAnimationXTile = 4;
            BaseUvAnimationYTile = 4;
            BaseUvAnimationCycles = 1f;
            BaseTintAlpha = 0.318f;
            BaseAlphas = DefaultAlphas;
            if (emitter == null)
            {
                return;
            }

            if (emitter.minEnergy > 0f) BaseMinEnergy = emitter.minEnergy;
            if (emitter.maxEnergy > 0f) BaseMaxEnergy = emitter.maxEnergy;
            if (emitter.minSize > 0f) BaseMinSize = emitter.minSize;
            if (emitter.maxSize > 0f) BaseMaxSize = emitter.maxSize;
            if (emitter.localVelocity.sqrMagnitude > 0.0001f) BaseLocalVelocity = emitter.localVelocity;
            BaseWorldVelocity = emitter.worldVelocity;

            ParticleAnimator animator = emitter.GetComponent<ParticleAnimator>();
            if (animator != null && animator.colorAnimation != null && animator.colorAnimation.Length > 0)
            {
                Color[] colors = animator.colorAnimation;
                var alphas = new float[colors.Length];
                for (int i = 0; i < colors.Length; i++)
                {
                    alphas[i] = colors[i].a;
                }

                BaseAlphas = alphas;
            }

            ParticleRenderer pr = emitter.GetComponent<ParticleRenderer>();
            if (pr != null)
            {
                if (pr.maxParticleSize > 0f) BaseMaxParticleSize = pr.maxParticleSize;
                BaseUvAnimationXTile = pr.uvAnimationXTile > 0 ? pr.uvAnimationXTile : 1;
                BaseUvAnimationYTile = pr.uvAnimationYTile > 0 ? pr.uvAnimationYTile : 1;
                BaseUvAnimationCycles = pr.uvAnimationCycles > 0f ? pr.uvAnimationCycles : 1f;
                Material shared = pr.sharedMaterial;
                if (shared != null)
                {
                    BaseTexture = shared.mainTexture;
                    if (shared.HasProperty("_TintColor"))
                    {
                        BaseTintAlpha = shared.GetColor("_TintColor").a;
                    }
                    else if (shared.HasProperty("_Color"))
                    {
                        BaseTintAlpha = shared.color.a;
                    }
                }
            }
        }

        /// <summary>Tints a pee particle emitter bright crimson red while preserving original fade alpha.</summary>
        internal static void TintPeeRed(ParticleEmitter emitter)
        {
            ApplyPeeStyle(emitter, current, PeeStyle.DefaultStyle, null, 0f);
        }

        /// <summary>Applies length, thickness, color/RGB, and shape/custom texture to a pee particle emitter without changing emission rate.</summary>
        internal static void ApplyPeeStyle(ParticleEmitter emitter, PlayerActions actions, PeeStyle style, Texture2D shapeTexture, float rainbowHue)
        {
            if (emitter == null)
            {
                return;
            }

            float baseMinEnergy = actions != null && actions.BaseMinEnergy > 0f ? actions.BaseMinEnergy : 2f;
            float baseMaxEnergy = actions != null && actions.BaseMaxEnergy > 0f ? actions.BaseMaxEnergy : 2f;
            float baseMinSize = actions != null && actions.BaseMinSize > 0f ? actions.BaseMinSize : 0.015f;
            float baseMaxSize = actions != null && actions.BaseMaxSize > 0f ? actions.BaseMaxSize : 0.015f;
            Vector3 baseLocalVel = actions != null && actions.BaseLocalVelocity.sqrMagnitude > 0.0001f ? actions.BaseLocalVelocity : new Vector3(0f, -8f, 0f);
            Vector3 baseWorldVel = actions != null ? actions.BaseWorldVelocity : Vector3.zero;
            float baseMaxParticleSize = actions != null && actions.BaseMaxParticleSize > 0f ? actions.BaseMaxParticleSize : 0.3f;
            int baseUvX = actions != null && actions.BaseUvAnimationXTile > 0 ? actions.BaseUvAnimationXTile : 4;
            int baseUvY = actions != null && actions.BaseUvAnimationYTile > 0 ? actions.BaseUvAnimationYTile : 4;
            float baseUvCycles = actions != null && actions.BaseUvAnimationCycles > 0f ? actions.BaseUvAnimationCycles : 1f;
            Texture baseTexture = actions != null ? actions.BaseTexture : null;
            float baseTintAlpha = actions != null && actions.BaseTintAlpha > 0f ? actions.BaseTintAlpha : 0.318f;
            float[] baseAlphas = actions != null && actions.BaseAlphas != null && actions.BaseAlphas.Length > 0 ? actions.BaseAlphas : DefaultAlphas;

            float len = PeeStyle.ClampScale(style.Length);
            float thick = PeeStyle.ClampScale(style.Thickness);
            float speed = Mathf.Abs(baseLocalVel.y) > 0.01f ? Mathf.Abs(baseLocalVel.y) : 8f;
            emitter.localVelocity = new Vector3(baseLocalVel.x, -speed * len, baseLocalVel.z);
            emitter.worldVelocity = baseWorldVel;

            float eMul = Mathf.Clamp(len, 0.4f, 6f);
            emitter.minEnergy = baseMinEnergy * eMul;
            emitter.maxEnergy = baseMaxEnergy * eMul;

            bool hasCustom = style.Shape == PeeShape.CustomImage && shapeTexture != null;
            float boost = hasCustom ? 3.5f : 1f;
            emitter.minSize = baseMinSize * thick * boost;
            emitter.maxSize = baseMaxSize * thick * boost;

            float cr, cg, cb;
            if (style.Rainbow)
            {
                PeeStyle.HueToRgb(rainbowHue, out cr, out cg, out cb);
            }
            else if (hasCustom)
            {
                cr = 1f;
                cg = 1f;
                cb = 1f;
            }
            else
            {
                cr = style.R / 255f;
                cg = style.G / 255f;
                cb = style.B / 255f;
            }

            ParticleAnimator animator = emitter.GetComponent<ParticleAnimator>();
            if (animator != null)
            {
                Color[] colors = animator.colorAnimation;
                if (colors != null && colors.Length > 0)
                {
                    for (int i = 0; i < colors.Length; i++)
                    {
                        float fade = i < colors.Length - 1 ? 1f : 0.8f;
                        float alpha = hasCustom
                            ? (i < colors.Length - 1 ? 1f : 0f)
                            : baseAlphas[Math.Min(i, baseAlphas.Length - 1)];
                        colors[i] = new Color(cr * fade, cg * fade, cb * fade, alpha);
                    }

                    animator.colorAnimation = colors;
                    animator.doesAnimateColor = true;
                }
            }

            bool useCustomTexture = style.Shape != PeeShape.Default && shapeTexture != null;
            ParticleRenderer pr = emitter.GetComponent<ParticleRenderer>();
            if (pr != null)
            {
                pr.maxParticleSize = Mathf.Clamp(Mathf.Max(baseMaxParticleSize, 0.28f * thick * (hasCustom ? 2f : 1f)), 0.3f, 2f);
                if (useCustomTexture)
                {
                    pr.uvAnimationXTile = 1;
                    pr.uvAnimationYTile = 1;
                    pr.uvAnimationCycles = 1f;
                }
                else
                {
                    pr.uvAnimationXTile = baseUvX;
                    pr.uvAnimationYTile = baseUvY;
                    pr.uvAnimationCycles = baseUvCycles;
                }
            }

            Renderer renderer = emitter.GetComponent<Renderer>();
            if (renderer != null && renderer.material != null)
            {
                Material mat = renderer.material;
                if (!useCustomTexture)
                {
                    if (baseTexture != null)
                    {
                        mat.mainTexture = baseTexture;
                    }
                }
                else
                {
                    mat.mainTexture = shapeTexture;
                    mat.mainTextureScale = Vector2.one;
                    mat.mainTextureOffset = Vector2.zero;
                }

                float tintAlpha = hasCustom
                    ? 0.92f
                    : (style.Shape == PeeShape.Circle || style.Shape == PeeShape.Square)
                        ? Mathf.Max(baseTintAlpha, 0.72f)
                        : baseTintAlpha;
                var tint = new Color(cr, cg, cb, tintAlpha);
                if (mat.HasProperty("_TintColor"))
                {
                    mat.SetColor("_TintColor", tint);
                }
                else if (mat.HasProperty("_Color"))
                {
                    mat.color = tint;
                }
            }
        }

        /// <summary>Finds them under the local player and says what was found. The other players' copies take them from here.</summary>
        public static PlayerActions Find(Transform player, Logger log)
        {
            current = new PlayerActions(player);
            int drinksFound = 0;
            for (int i = 0; i < current.drinks.Length; i++)
            {
                drinksFound += current.drinks[i] != null ? 1 : 0;
            }

            log.Info(
                LogCategory.Player,
                "What the others see this player do with their hands: drinking " + (current.drinkHand == null ? "NOT FOUND" : drinksFound + " of " + Drinks.Length + " drinks")
                + "; smoking " + (current.smoking == null ? "NOT FOUND" : current.Cigarette == null ? "found, without its cigarette" : "found") + Emitter(", breath", current.Breath)
                + "; peeing " + (current.stream == null ? "NOT FOUND" : "found") + Emitter(", stream", current.Stream)
                + (current.PeeSound == null ? ", no sound" : ", sound '" + (current.PeeSound.clip == null ? "none" : current.PeeSound.clip.name) + "' (loop " + current.PeeSound.loop
                   + ", volume " + Format(current.PeeSound.volume) + ")") + "; " + (current.drinkPoseProblem ?? "how each drink is held at the mouth read from the hand's clips")
                + "; the middle finger's hand " + (current.FingerHand == null ? "NOT FOUND" : "found, held up " + Format(current.FingerSeconds) + " s") + ".");
            return current;
        }

        /// <summary>
        /// How the game holds what is drunk from with that detail, from the eyes: at the mouth, how it is turned, and where on
        /// it the lips go, in its own coordinates; with the hand down, how it is turned. False if that could not be read.
        /// </summary>
        public bool DrinkPose(int detail, out Quaternion atMouth, out Vector3 lips, out Quaternion down)
        {
            int i = detail - 1;
            bool known = drinkPoseProblem == null && i >= 0 && i < drinks.Length && drinks[i] != null;
            atMouth = known ? drinkTurn[i] : Quaternion.identity;
            lips = known ? drinkLips[i] : Vector3.zero;
            down = known ? drinkRest[i] : Quaternion.identity;
            return known;
        }

        /// <summary>What can be drunk from with that detail, to be copied; null if unknown.</summary>
        public Transform Drink(int detail)
        {
            return detail >= 1 && detail <= drinks.Length ? drinks[detail - 1] : null;
        }

        /// <summary>Writes into the pose what the player does now with their hands.</summary>
        public void Read(ref PlayerPose pose)
        {
            // Unity's null check is also true for a destroyed object.
            if (stream != null && stream.activeSelf)
            {
                pose.Activity = PlayerActivity.Peeing;
                pose.ActivityDetail = 0;
                return;
            }

            if ((drinkOn != null && drinkOn.Value) || (drinkHand != null && drinkHand.gameObject.activeSelf))
            {
                pose.Activity = PlayerActivity.Drinking;
                pose.ActivityDetail = 0;
                for (int i = 0; i < drinks.Length; i++)
                {
                    if (drinks[i] != null && drinks[i].gameObject.activeInHierarchy)
                    {
                        pose.ActivityDetail = (byte)(i + 1);
                        break;
                    }
                }

                return;
            }

            if (smoking != null && smoking.activeSelf)
            {
                pose.Activity = PlayerActivity.Smoking;
                string state = smokingMachine == null ? null : smokingMachine.ActiveStateName;
                pose.ActivityDetail = Array.IndexOf(Drawing, state) >= 0 ? PlayerPose.SmokeDrawing
                    : Array.IndexOf(Breathing, state) >= 0 ? PlayerPose.SmokeBreathing : PlayerPose.SmokeHolding;
            }
        }

        // The hand is off until the player drinks: its clips are sampled on it and it is put back as it was.
        private void ReadDrinkPose(Transform eyes)
        {
            Animation hand = drinkHand == null ? null : drinkHand.GetComponent<Animation>();
            if (hand == null || eyes == null)
            {
                drinkPoseProblem = "the hand's clips NOT FOUND: drinks are held as they come";
                return;
            }

            Vector3 place = drinkHand.localPosition;
            Quaternion turn = drinkHand.localRotation;
            try
            {
                drinkPoseProblem = SampleClip(hand, DrinkClip, false, eyes) ?? SampleClip(hand, ShortDrinkClip, true, eyes);
            }
            finally
            {
                drinkHand.localPosition = place;
                drinkHand.localRotation = turn;
            }
        }

        // For the drinks that clip is played with: how they are turned at its start, and at the mouth, where it turns the
        // hand the furthest from that. Returns what went wrong, or null.
        private string SampleClip(Animation hand, string name, bool shortClip, Transform eyes)
        {
            AnimationState state = hand[name];
            if (state == null || state.clip == null)
            {
                return "the hand's clip '" + name + "' NOT FOUND: drinks are held as they come";
            }

            AnimationClip clip = state.clip;
            clip.SampleAnimation(drinkHand.gameObject, 0f);
            Quaternion start = drinkHand.localRotation;
            for (int i = 0; i < drinks.Length; i++)
            {
                if (drinks[i] != null && (Array.IndexOf(ShortDrinks, Drinks[i]) >= 0) == shortClip)
                {
                    drinkRest[i] = Quaternion.Inverse(eyes.rotation) * drinks[i].rotation;
                    drinkLips[i] = TopSide(drinks[i], eyes.up);
                }
            }

            float furthest = 0f;
            float at = 0f;
            for (float t = 0f; t <= clip.length; t += SampleStep)
            {
                clip.SampleAnimation(drinkHand.gameObject, t);
                float angle = Quaternion.Angle(start, drinkHand.localRotation);
                if (angle > furthest)
                {
                    furthest = angle;
                    at = t;
                }
            }

            if (furthest < 1f)
            {
                return "the hand's clip '" + name + "' does not turn it: drinks are held as they come";
            }

            clip.SampleAnimation(drinkHand.gameObject, at);
            for (int i = 0; i < drinks.Length; i++)
            {
                if (drinks[i] != null && (Array.IndexOf(ShortDrinks, Drinks[i]) >= 0) == shortClip)
                {
                    drinkTurn[i] = Quaternion.Inverse(eyes.rotation) * drinks[i].rotation;
                }
            }

            return null;
        }

        // Of the six sides of a thing's mesh, the middle of the one that faces most that way, in the thing's coordinates.
        private static Vector3 TopSide(Transform thing, Vector3 up)
        {
            MeshFilter filter = thing.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null)
            {
                return Vector3.zero;
            }

            Bounds bounds = filter.sharedMesh.bounds;
            Vector3 best = bounds.center;
            float most = float.MinValue;
            for (int axis = 0; axis < 3; axis++)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    Vector3 facing = Vector3.zero;
                    facing[axis] = sign;
                    float upness = Vector3.Dot(thing.TransformDirection(facing), up);
                    if (upness > most)
                    {
                        most = upness;
                        best = bounds.center;
                        best[axis] += sign * bounds.extents[axis];
                    }
                }
            }

            return best;
        }

        private static Transform FindBelow(Transform at, string name)
        {
            if (at.name == name)
            {
                return at;
            }

            for (int i = 0; i < at.childCount; i++)
            {
                Transform found = FindBelow(at.GetChild(i), name);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static string Emitter(string what, ParticleEmitter emitter)
        {
            if (emitter == null)
            {
                return what + " NOT FOUND";
            }

            return what + " (emission " + Format(emitter.minEmission) + " to " + Format(emitter.maxEmission) + ", life " + Format(emitter.minEnergy) + " to "
                + Format(emitter.maxEnergy) + " s, size " + Format(emitter.minSize) + " to " + Format(emitter.maxSize) + ", velocity local " + emitter.localVelocity
                + " world " + emitter.worldVelocity + ", world space " + emitter.useWorldSpace + ")";
        }

        private static string Format(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
