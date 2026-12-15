using System.Collections.Generic;
using SummerSync.Core.Weapons;
using SummerSync.Unity.Assets;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Instantiates a Blender-modeled MSC gun and drives all its articulated animations:
    /// equip swing, idle sway/bob, mouse lag, ADS lerp, recoil kick/pitch/roll, slide/bolt blowback,
    /// shotgun pump rack, detachable magazine drop/insert, RPG warhead slide-in, trigger pull,
    /// muzzle flash + light, and spinning brass/red shell casing ejection.
    /// </summary>
    internal sealed class WeaponRig
    {
        private readonly bool firstPerson;
        private readonly Transform root;
        private readonly Transform pivot;
        private readonly Dictionary<WeaponId, WeaponVisual> visuals = new Dictionary<WeaponId, WeaponVisual>();
        private readonly List<ShellCasing> shells = new List<ShellCasing>();

        private WeaponId shownWeapon = WeaponId.None;
        private WeaponVisual active;

        private float equipProgress = 1f;
        private float recoilZ;
        private float recoilPitch;
        private float recoilRoll;
        private float slideBack;
        private float pumpTimer;
        private float triggerPull;
        private float flashTimer;
        private float adsBlend;
        private float swayPhase;
        private Vector2 mouseLag;
        private float pendingEjectTimer = -1f;
        private WeaponSpec pendingEjectSpec;
        private bool reloadAudioPlayed;
        private float drumAngle;
        private float targetDrumAngle;
        private float rotorAngle;
        private float rotorSpinSpeed;
        private float boltCycleTimer;
        private bool meshHiddenForScope;

        private sealed class WeaponVisual
        {
            public GameObject Root;
            public Transform SlideOrBolt;
            public Vector3 SlideRest;
            public Transform Magazine;
            public Vector3 MagRest;
            public Transform Grenades;
            public Vector3 GrenadesRest;
            public Transform Pump;
            public Vector3 PumpRest;
            public Transform Rocket;
            public Vector3 RocketRest;
            public Transform Trigger;
            public Vector3 TriggerRest;
            public Transform Muzzle;
            public Transform VapeLed;
            public Light VapeGlowLight;
            public GameObject FlashMesh;
            public Light FlashLight;
        }

        private sealed class ShellCasing
        {
            public GameObject Go;
            public Vector3 Velocity;
            public Vector3 Spin;
            public float Age;
        }

        public WeaponRig(Transform parent, string name, bool firstPerson)
        {
            this.firstPerson = firstPerson;
            root = new GameObject(name).transform;
            root.parent = parent;
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;
            root.localScale = Vector3.one;

            pivot = new GameObject("Pivot").transform;
            pivot.parent = root;
            pivot.localPosition = Vector3.zero;
            pivot.localRotation = Quaternion.identity;
            pivot.localScale = Vector3.one;
        }

        public Transform Root
        {
            get { return root; }
        }

        public bool IsAlive
        {
            get { return root != null && pivot != null; }
        }

        public float AdsBlend
        {
            get { return adsBlend; }
        }

        public Vector3 MuzzleWorldPosition
        {
            get
            {
                if (active != null && active.Muzzle != null)
                {
                    return active.Muzzle.position;
                }

                return pivot != null ? pivot.position + pivot.forward * 0.45f : Vector3.zero;
            }
        }

        public Vector3 MuzzleWorldForward
        {
            get
            {
                if (active != null && active.Muzzle != null)
                {
                    return active.Muzzle.forward;
                }

                return pivot != null ? pivot.forward : Vector3.forward;
            }
        }

        public void SetMeshHiddenForScope(bool hidden)
        {
            if (meshHiddenForScope == hidden) return;
            meshHiddenForScope = hidden;
            if (active != null && active.Root != null)
            {
                active.Root.SetActive(!hidden);
            }
        }

        public void SetWeapon(WeaponId id)
        {
            if (shownWeapon == id)
            {
                return;
            }

            if (active != null && active.Root != null)
            {
                active.Root.SetActive(false);
            }

            shownWeapon = id;
            active = null;
            equipProgress = 0f;
            recoilZ = 0f;
            recoilPitch = 0f;
            recoilRoll = 0f;
            slideBack = 0f;
            pumpTimer = 0f;
            flashTimer = 0f;
            pendingEjectTimer = -1f;
            reloadAudioPlayed = false;
            drumAngle = 0f;
            targetDrumAngle = 0f;
            rotorSpinSpeed = 0f;
            boltCycleTimer = 0f;
            meshHiddenForScope = false;

            if (id == WeaponId.None)
            {
                return;
            }

            WeaponVisual vis;
            if (!visuals.TryGetValue(id, out vis) || vis.Root == null)
            {
                vis = BuildVisual(id);
                if (vis == null)
                {
                    return;
                }

                visuals[id] = vis;
            }

            active = vis;
            active.Root.SetActive(true);
        }

        public void TriggerShot(WeaponSpec spec)
        {
            if (spec == null || active == null)
            {
                return;
            }

            float recoilScale = Mathf.Lerp(1f, 0.58f, adsBlend);
            recoilZ = Mathf.Min(recoilZ + spec.RecoilKick * recoilScale, spec.RecoilKick * 2.0f);
            recoilPitch = Mathf.Min(recoilPitch + spec.RecoilPitch * recoilScale, spec.RecoilPitch * 2.2f);
            recoilRoll = UnityEngine.Random.Range(-2.8f, 2.8f) * recoilScale;
            slideBack = 1f;
            triggerPull = 1f;
            flashTimer = spec.IsExplosive ? 0.11f : 0.055f;

            if (spec.ReloadStyle == WeaponReloadStyle.PumpTube)
            {
                pumpTimer = 0.56f;
            }
            else if (spec.IsSniper)
            {
                boltCycleTimer = 0.72f;
            }
            else if (spec.IsGrenadeLauncher)
            {
                targetDrumAngle += 60f;
            }
            else if (spec.IsWidowmaker)
            {
                rotorSpinSpeed = 980f;
            }

            if (!spec.IsExplosive && !spec.IsWidowmaker && !spec.IsFlamethrower && !spec.IsPhysicsGun && !spec.IsVape)
            {
                if (spec.EjectDelay <= 0.025f)
                {
                    SpawnShell(spec);
                }
                else
                {
                    pendingEjectTimer = spec.EjectDelay;
                    pendingEjectSpec = spec;
                }
            }
        }

        public void UpdateAnimation(
            float dt,
            WeaponSpec spec,
            bool aiming,
            bool reloading,
            float reloadProgress,
            int loadedAmmo,
            float moveSpeed,
            float mouseDx,
            float mouseDy,
            AudioSource foleySource)
        {
            UpdateShells(dt);

            if (active == null || spec == null)
            {
                return;
            }

            if (pendingEjectTimer >= 0f)
            {
                pendingEjectTimer -= dt;
                if (pendingEjectTimer <= 0f)
                {
                    pendingEjectTimer = -1f;
                    SpawnShell(pendingEjectSpec);
                }
            }

            // Equip raise animation.
            equipProgress = Mathf.MoveTowards(equipProgress, 1f, dt * 4.2f);
            float equipEase = 1f - Mathf.Pow(1f - equipProgress, 3f);

            // ADS lerp (or smooth vape mouth-raise inhale transition).
            float targetAds = (aiming && !reloading && (firstPerson || spec.IsVape)) ? 1f : 0f;
            adsBlend = Mathf.MoveTowards(adsBlend, targetAds, dt * (spec.IsVape ? 6.5f : 9.0f));

            // Recoil spring recovery.
            float damp = Mathf.Exp(-dt * 14f);
            recoilZ *= damp;
            recoilPitch *= damp;
            recoilRoll *= damp;
            slideBack = Mathf.MoveTowards(slideBack, 0f, dt * 13f);
            triggerPull = Mathf.MoveTowards(triggerPull, 0f, dt * 12f);

            // Mouse sway + walk bob.
            mouseLag.x = Mathf.Lerp(mouseLag.x, Mathf.Clamp(-mouseDx * 0.008f, -0.028f, 0.028f), dt * 10f);
            mouseLag.y = Mathf.Lerp(mouseLag.y, Mathf.Clamp(-mouseDy * 0.008f, -0.024f, 0.024f), dt * 10f);

            float speedFactor = Mathf.Clamp01(moveSpeed / 4.5f);
            swayPhase += dt * (1.8f + speedFactor * 7.2f);
            float bobScale = (1f - adsBlend * 0.92f) * (0.003f + speedFactor * 0.010f);
            float bobX = Mathf.Cos(swayPhase) * bobScale;
            float bobY = Mathf.Abs(Mathf.Sin(swayPhase)) * bobScale * 1.15f;

            Vector3 hipPos = HipOffset(spec.Id);
            Vector3 adsPos = AdsOffset(spec.Id);
            Vector3 basePos = firstPerson
                ? Vector3.Lerp(hipPos, adsPos, adsBlend)
                : (spec.IsVape
                    ? Vector3.Lerp(ThirdPersonOffset(spec.Id), new Vector3(0.03f, -0.09f, 0.22f), adsBlend)
                    : ThirdPersonOffset(spec.Id));

            Vector3 animPos = basePos;
            Vector3 animEuler = Vector3.zero;
            if (spec.IsVape && firstPerson)
            {
                animEuler = Vector3.Lerp(new Vector3(8f, -20f, 8f), new Vector3(-46f, -6f, 10f), adsBlend);
            }

            // Equip raise from lower-right.
            animPos.y -= (1f - equipEase) * 0.24f;
            animEuler.x += (1f - equipEase) * 32f;
            animEuler.y += (1f - equipEase) * -18f;

            if (firstPerson)
            {
                animPos.x += bobX + mouseLag.x * (1f - adsBlend * 0.88f);
                animPos.y -= bobY - mouseLag.y * (1f - adsBlend * 0.88f);
            }

            // Recoil kickback and muzzle flip.
            animPos.z -= recoilZ;
            animPos.y += recoilZ * 0.18f;
            animEuler.x -= recoilPitch;
            animEuler.z += recoilRoll;

            // Reload whole-weapon tilt + articulated part motion.
            if (!reloading)
            {
                reloadAudioPlayed = false;
            }
            else
            {
                ApplyReloadPose(spec, reloadProgress, ref animPos, ref animEuler, foleySource);
            }

            pivot.localPosition = animPos;
            pivot.localRotation = Quaternion.Euler(animEuler);

            // Animated slide/bolt blowback (locks back on empty pistol; bolt lift/pull on Sniper;
            // spinning 6-barrel cluster on Widowmaker; pulsing emitter claws on Physics Gun!).
            if (active.SlideOrBolt != null)
            {
                if (spec.IsWidowmaker)
                {
                    if (aiming && !reloading)
                    {
                        rotorSpinSpeed = Mathf.MoveTowards(rotorSpinSpeed, 980f, dt * 2400f);
                    }
                    else
                    {
                        rotorSpinSpeed = Mathf.MoveTowards(rotorSpinSpeed, 0f, dt * 620f);
                    }
                    rotorAngle = (rotorAngle + rotorSpinSpeed * dt) % 360f;
                    active.SlideOrBolt.localPosition = active.SlideRest;
                    active.SlideOrBolt.localRotation = Quaternion.Euler(0f, 0f, rotorAngle);
                }
                else if (spec.IsPhysicsGun)
                {
                    float activePulse = aiming ? (1.06f + 0.05f * Mathf.Sin(Time.time * 22f)) : 1.0f;
                    float clawRoll = aiming ? (Mathf.Sin(Time.time * 12f) * 4.5f) : 0f;
                    active.SlideOrBolt.localPosition = active.SlideRest + new Vector3(0f, 0f, aiming ? 0.012f : 0f);
                    active.SlideOrBolt.localScale = new Vector3(activePulse, activePulse, 1f);
                    active.SlideOrBolt.localRotation = Quaternion.Euler(0f, 0f, clawRoll);
                }
                else if (spec.IsSniper)
                {
                    float boltBack = 0f;
                    float boltLift = 0f;
                    if (boltCycleTimer > 0f)
                    {
                        boltCycleTimer -= dt;
                        if (boltCycleTimer < 0f) boltCycleTimer = 0f;
                        float u = 1f - (boltCycleTimer / 0.72f);
                        if (u > 0.16f && u < 0.88f)
                        {
                            float p = (u - 0.16f) / 0.72f;
                            boltBack = Mathf.Sin(p * Mathf.PI);
                            boltLift = Mathf.Sin(Mathf.Clamp01(p * 1.4f) * Mathf.PI) * 52f;
                        }
                    }
                    active.SlideOrBolt.localPosition = active.SlideRest + new Vector3(0f, 0f, -0.082f * boltBack);
                    active.SlideOrBolt.localRotation = Quaternion.Euler(0f, 0f, boltLift);
                }
                else
                {
                    float lockEmpty = (spec.Id == WeaponId.Pistol && loadedAmmo <= 0 && !reloading) ? 0.85f : 0f;
                    float reloadRack = 0f;
                    if (reloading && spec.ReloadStyle == WeaponReloadStyle.Magazine && reloadProgress > 0.76f)
                    {
                        float u = (reloadProgress - 0.76f) / 0.24f;
                        reloadRack = Mathf.Sin(u * Mathf.PI);
                    }

                    float travel = spec.Id == WeaponId.Pistol ? 0.042f : 0.068f;
                    float amount = Mathf.Max(Mathf.Max(slideBack, lockEmpty), reloadRack);
                    active.SlideOrBolt.localPosition = active.SlideRest + new Vector3(0f, 0f, -travel * amount);
                }
            }

            // Animated pump-action forend (after every shotgun blast + end of reload).
            if (active.Pump != null)
            {
                float pumpAmount = 0f;
                if (pumpTimer > 0f)
                {
                    pumpTimer -= dt;
                    if (pumpTimer < 0f) pumpTimer = 0f;
                    float u = 1f - (pumpTimer / 0.56f);
                    if (u > 0.22f && u < 0.86f)
                    {
                        float p = (u - 0.22f) / 0.64f;
                        pumpAmount = Mathf.Sin(p * Mathf.PI);
                    }
                }
                else if (reloading && reloadProgress > 0.78f)
                {
                    float p = (reloadProgress - 0.78f) / 0.22f;
                    pumpAmount = Mathf.Sin(p * Mathf.PI);
                }

                active.Pump.localPosition = active.PumpRest + new Vector3(0f, 0f, -0.095f * pumpAmount);
            }

            // Detachable magazine / revolving drum / fuel tank / laser power cell animation.
            if (active.Magazine != null)
            {
                if (spec.ReloadStyle == WeaponReloadStyle.DrumCylinder)
                {
                    drumAngle = Mathf.MoveTowards(drumAngle, targetDrumAngle, dt * 420f);
                    float spin = reloading ? (reloadProgress * 360f) : drumAngle;
                    float tiltOut = reloading ? (Mathf.Sin(reloadProgress * Mathf.PI) * 0.045f) : 0f;
                    Quaternion drumRot = Quaternion.Euler(0f, 0f, spin);
                    active.Magazine.localPosition = active.MagRest + new Vector3(tiltOut, 0f, 0f);
                    active.Magazine.localRotation = drumRot;
                    if (active.Grenades != null)
                    {
                        active.Grenades.localPosition = active.GrenadesRest + new Vector3(tiltOut, 0f, 0f);
                        active.Grenades.localRotation = drumRot;
                    }
                }
                else if (reloading && (spec.ReloadStyle == WeaponReloadStyle.Magazine
                    || spec.ReloadStyle == WeaponReloadStyle.FuelTank
                    || spec.ReloadStyle == WeaponReloadStyle.LaserCell))
                {
                    float drop = 0f;
                    if (reloadProgress < 0.35f)
                    {
                        drop = reloadProgress / 0.35f;
                    }
                    else if (reloadProgress < 0.52f)
                    {
                        drop = 1f;
                    }
                    else if (reloadProgress < 0.76f)
                    {
                        drop = 1f - ((reloadProgress - 0.52f) / 0.24f);
                    }

                    active.Magazine.localPosition = active.MagRest + new Vector3(0f, -0.22f * drop, -0.03f * drop);
                    active.Magazine.localRotation = Quaternion.Euler(14f * drop, 0f, 0f);
                }
                else if (reloading && spec.ReloadStyle == WeaponReloadStyle.VapePod)
                {
                    float lift = Mathf.Sin(reloadProgress * Mathf.PI);
                    active.Magazine.localPosition = active.MagRest + new Vector3(0f, 0.055f * lift, 0f);
                    active.Magazine.localRotation = Quaternion.Euler(0f, reloadProgress * 360f, 0f);
                }
                else
                {
                    active.Magazine.localPosition = active.MagRest;
                    active.Magazine.localRotation = Quaternion.identity;
                }
            }

            // RPG PG-7V warhead visibility & slide-in reload.
            if (active.Rocket != null)
            {
                if (loadedAmmo <= 0 && !reloading)
                {
                    active.Rocket.gameObject.SetActive(false);
                }
                else if (reloading && spec.ReloadStyle == WeaponReloadStyle.RpgTube)
                {
                    bool visible = reloadProgress >= 0.30f;
                    active.Rocket.gameObject.SetActive(visible);
                    if (visible)
                    {
                        float insert = Mathf.Clamp01((reloadProgress - 0.30f) / 0.52f);
                        float ease = 1f - Mathf.Pow(1f - insert, 2f);
                        active.Rocket.localPosition = active.RocketRest + new Vector3(0f, 0f, (1f - ease) * 0.36f);
                    }
                }
                else
                {
                    active.Rocket.gameObject.SetActive(true);
                    active.Rocket.localPosition = active.RocketRest;
                }
            }

            // Trigger pull rotation (or vape fire button press inward!).
            if (active.Trigger != null)
            {
                if (spec.IsVape)
                {
                    float press = aiming && !reloading ? 1f : 0f;
                    active.Trigger.localPosition = active.TriggerRest + new Vector3(0f, 0f, 0.0028f * press);
                }
                else
                {
                    active.Trigger.localRotation = Quaternion.Euler(22f * triggerPull, 0f, 0f);
                }
            }

            // Glowing dynamic lights on Vape, Widowmaker, Flamethrower pilot flame, and GMod Physics Gun!
            if (active.VapeGlowLight != null)
            {
                if (spec.IsVape)
                {
                    bool puffing = aiming && !reloading;
                    active.VapeGlowLight.enabled = true;
                    float pulse = puffing ? (1.15f + 0.35f * Mathf.Sin(Time.time * 16f)) : 0.25f;
                    active.VapeGlowLight.intensity = pulse;
                    active.VapeGlowLight.color = puffing
                        ? new Color(0.20f, 0.88f, 1.0f)
                        : new Color(0.15f, 0.65f, 0.90f);
                }
                else if (spec.IsWidowmaker)
                {
                    bool firing = (aiming || rotorSpinSpeed > 80f) && !reloading;
                    active.VapeGlowLight.enabled = true;
                    active.VapeGlowLight.color = new Color(1.0f, 0.14f, 0.08f);
                    active.VapeGlowLight.intensity = firing
                        ? (2.6f + 0.85f * Mathf.Sin(Time.time * 42f))
                        : (0.45f + 0.15f * Mathf.Sin(Time.time * 5f));
                }
                else if (spec.IsFlamethrower)
                {
                    bool burning = aiming && !reloading;
                    active.VapeGlowLight.enabled = true;
                    active.VapeGlowLight.color = new Color(1.0f, 0.45f, 0.08f);
                    active.VapeGlowLight.intensity = burning
                        ? (3.4f + 0.9f * Mathf.Sin(Time.time * 36f))
                        : (0.65f + 0.22f * Mathf.Sin(Time.time * 18f));
                }
                else if (spec.IsPhysicsGun)
                {
                    active.VapeGlowLight.enabled = true;
                    active.VapeGlowLight.color = new Color(0.10f, 0.82f, 1.0f);
                    active.VapeGlowLight.intensity = aiming
                        ? (2.8f + 0.65f * Mathf.Sin(Time.time * 28f))
                        : (0.85f + 0.20f * Mathf.Sin(Time.time * 4f));
                }
            }

            // Muzzle flash & dynamic point light.
            if (flashTimer > 0f)
            {
                flashTimer -= dt;
                bool show = flashTimer > 0f;
                if (active.FlashMesh != null)
                {
                    active.FlashMesh.SetActive(show);
                    if (show)
                    {
                        active.FlashMesh.transform.localRotation = Quaternion.Euler(0f, 0f, UnityEngine.Random.Range(0f, 360f));
                        float s = (spec.IsExplosive ? 1.8f : 1.0f) * UnityEngine.Random.Range(0.82f, 1.25f);
                        active.FlashMesh.transform.localScale = new Vector3(s, s, s * 1.4f);
                    }
                }

                if (active.FlashLight != null)
                {
                    active.FlashLight.enabled = show;
                }
            }
            else
            {
                if (active.FlashMesh != null && active.FlashMesh.activeSelf) active.FlashMesh.SetActive(false);
                if (active.FlashLight != null && active.FlashLight.enabled) active.FlashLight.enabled = false;
            }
        }

        private void ApplyReloadPose(
            WeaponSpec spec,
            float p,
            ref Vector3 pos,
            ref Vector3 euler,
            AudioSource foleySource)
        {
            float env = Mathf.Sin(Mathf.Clamp01(p) * Mathf.PI);

            if (!reloadAudioPlayed && foleySource != null)
            {
                reloadAudioPlayed = true;
                foleySource.pitch = 1f;
                foleySource.PlayOneShot(WeaponAudio.ReloadFor(spec.Id), 0.85f);
            }

            if (spec.ReloadStyle == WeaponReloadStyle.Magazine
                || spec.ReloadStyle == WeaponReloadStyle.FuelTank
                || spec.ReloadStyle == WeaponReloadStyle.LaserCell)
            {
                pos.y -= 0.055f * env;
                pos.x -= 0.03f * env;
                euler.x += 18f * env;
                euler.z += 28f * env;
            }
            else if (spec.ReloadStyle == WeaponReloadStyle.DrumCylinder)
            {
                pos.y -= 0.045f * env;
                euler.x += 14f * env;
                euler.z -= 32f * env;
            }
            else if (spec.ReloadStyle == WeaponReloadStyle.PumpTube)
            {
                pos.y -= 0.04f * env;
                euler.x -= 22f * env;
                euler.z -= 34f * env;
                float pulse = Mathf.Sin(p * Mathf.PI * 6f);
                pos.y += Mathf.Max(0f, pulse) * 0.014f;
            }
            else if (spec.ReloadStyle == WeaponReloadStyle.VapePod)
            {
                pos.y -= 0.03f * env;
                euler.x += 22f * env;
                euler.z += 20f * env;
            }
            else
            {
                // RPG-7 dipped forward to load warhead into tube.
                pos.y -= 0.09f * env;
                pos.z += 0.06f * env;
                euler.x += 26f * env;
                euler.y -= 18f * env;
            }
        }

        private WeaponVisual BuildVisual(WeaponId id)
        {
            WeaponSpec spec = WeaponCatalog.Get(id);
            if (spec == null) return null;

            SsmAsset asset = MeshBundle.Load(spec.ResourceName);
            if (asset == null) return null;

            var holder = new GameObject("Gun_" + spec.ShortName);
            holder.transform.parent = pivot;
            holder.transform.localPosition = Vector3.zero;
            holder.transform.localRotation = Quaternion.identity;
            holder.transform.localScale = firstPerson ? Vector3.one : (Vector3.one * 0.92f);

            Dictionary<string, Transform> parts = MeshBundle.InstantiateAll(asset, holder.transform, !firstPerson, null);
            var vis = new WeaponVisual { Root = holder };

            Transform t;
            if (parts.TryGetValue("slide", out t) || parts.TryGetValue("bolt", out t))
            {
                vis.SlideOrBolt = t;
                vis.SlideRest = t.localPosition;
            }
            if (parts.TryGetValue("mag", out t))
            {
                vis.Magazine = t;
                vis.MagRest = t.localPosition;
            }
            if (parts.TryGetValue("grenades", out t))
            {
                vis.Grenades = t;
                vis.GrenadesRest = t.localPosition;
            }
            if (parts.TryGetValue("pump", out t))
            {
                vis.Pump = t;
                vis.PumpRest = t.localPosition;
            }
            if (parts.TryGetValue("rocket", out t))
            {
                vis.Rocket = t;
                vis.RocketRest = t.localPosition;
            }
            if (parts.TryGetValue("trigger", out t))
            {
                vis.Trigger = t;
                vis.TriggerRest = t.localPosition;
            }

            if (parts.TryGetValue("muzzle", out t))
            {
                vis.Muzzle = t;
            }
            else
            {
                var fallback = new GameObject("muzzle").transform;
                fallback.parent = holder.transform;
                fallback.localPosition = new Vector3(0f, 0.05f, 0.45f);
                vis.Muzzle = fallback;
            }

            if (parts.TryGetValue("led", out t))
            {
                vis.VapeLed = t;
            }

            if (spec.IsVape || spec.IsWidowmaker || spec.IsFlamethrower || spec.IsPhysicsGun)
            {
                var glowGo = new GameObject("EnergyGlow");
                glowGo.transform.parent = vis.VapeLed != null ? vis.VapeLed : vis.Muzzle;
                glowGo.transform.localPosition = spec.IsVape ? new Vector3(0f, 0.02f, -0.04f) : Vector3.zero;
                Light glow = glowGo.AddComponent<Light>();
                glow.type = LightType.Point;
                glow.color = spec.IsWidowmaker
                    ? new Color(1.0f, 0.14f, 0.08f)
                    : (spec.IsFlamethrower ? new Color(1.0f, 0.45f, 0.08f) : new Color(0.14f, 0.85f, 1.0f));
                glow.intensity = 0.6f;
                glow.range = spec.IsVape ? 0.75f : (spec.IsFlamethrower ? 5.5f : 3.2f);
                glow.enabled = true;
                vis.VapeGlowLight = glow;
                if (spec.IsVape || spec.IsFlamethrower || spec.IsPhysicsGun)
                {
                    return vis;
                }
            }

            // Realistic soft additive starburst muzzle flash sprites (no opaque cubes/spheres!).
            var flashRoot = new GameObject("MuzzleFlash");
            flashRoot.transform.parent = vis.Muzzle;
            flashRoot.transform.localPosition = new Vector3(0f, 0f, 0.06f);
            flashRoot.transform.localRotation = Quaternion.identity;

            Shader addShader = Shader.Find("Particles/Additive")
                ?? Shader.Find("Legacy Shaders/Particles/Additive")
                ?? MeshBundle.UnlitShader;
            var flashMat = new Material(addShader);
            flashMat.mainTexture = WeaponDestruction.MakeSparkStarTexture();
            string cprop = flashMat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
            flashMat.SetColor(cprop, new Color(1.0f, 0.78f, 0.28f, 0.95f));

            Mesh flashQuad = WeaponDestruction.BuildParticleQuadMesh();
            for (int f = 0; f < 3; f++)
            {
                var plane = new GameObject("FlashPlane" + f);
                plane.transform.parent = flashRoot.transform;
                plane.transform.localPosition = f == 0 ? Vector3.zero : new Vector3(0f, 0f, 0.05f);
                plane.transform.localRotation = f == 0
                    ? Quaternion.identity
                    : Quaternion.Euler(f == 1 ? 0f : 90f, 90f, 0f);
                plane.transform.localScale = f == 0 ? new Vector3(0.22f, 0.22f, 1f) : new Vector3(0.26f, 0.14f, 1f);
                plane.AddComponent<MeshFilter>().sharedMesh = flashQuad;
                MeshRenderer pr = plane.AddComponent<MeshRenderer>();
                pr.sharedMaterial = flashMat;
                pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            flashRoot.SetActive(false);
            vis.FlashMesh = flashRoot;

            var lightGo = new GameObject("FlashLight");
            lightGo.transform.parent = vis.Muzzle;
            lightGo.transform.localPosition = new Vector3(0f, 0f, 0.08f);
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.78f, 0.35f);
            light.intensity = firstPerson ? 2.4f : 2.0f;
            light.range = 6.5f;
            light.enabled = false;
            vis.FlashLight = light;

            return vis;
        }

        private void SpawnShell(WeaponSpec spec)
        {
            if (active == null || pivot == null) return;

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "ShellCasing";
            Collider col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);

            Transform origin = active.SlideOrBolt ?? pivot;
            go.transform.position = origin.position + pivot.right * 0.04f + pivot.up * 0.02f;
            go.transform.rotation = pivot.rotation * Quaternion.Euler(90f, 0f, 0f);
            go.transform.localScale = spec.RedShell
                ? new Vector3(0.018f, 0.030f, 0.018f)
                : new Vector3(0.009f, 0.016f, 0.009f);

            Material mat = MeshBundle.CreateMaterial(
                spec.RedShell ? SsmMaterialKind.Polymer : SsmMaterialKind.Brass,
                spec.RedShell ? new Color32(175, 28, 22, 255) : new Color32(198, 165, 72, 255));
            go.GetComponent<Renderer>().material = mat;

            Vector3 vel = pivot.right * UnityEngine.Random.Range(1.6f, 2.7f)
                + pivot.up * UnityEngine.Random.Range(0.9f, 1.6f)
                - pivot.forward * UnityEngine.Random.Range(0.2f, 0.8f);

            shells.Add(new ShellCasing
            {
                Go = go,
                Velocity = vel,
                Spin = new Vector3(
                    UnityEngine.Random.Range(-650f, 650f),
                    UnityEngine.Random.Range(-650f, 650f),
                    UnityEngine.Random.Range(-650f, 650f)),
                Age = 0f,
            });
        }

        private void UpdateShells(float dt)
        {
            for (int i = shells.Count - 1; i >= 0; i--)
            {
                ShellCasing s = shells[i];
                s.Age += dt;
                if (s.Go == null || s.Age > 1.25f)
                {
                    if (s.Go != null) Object.Destroy(s.Go);
                    shells.RemoveAt(i);
                    continue;
                }

                s.Velocity.y -= 9.81f * dt;
                s.Go.transform.position += s.Velocity * dt;
                s.Go.transform.Rotate(s.Spin * dt, Space.Self);
            }
        }

        public void Destroy()
        {
            for (int i = 0; i < shells.Count; i++)
            {
                if (shells[i].Go != null) Object.Destroy(shells[i].Go);
            }
            shells.Clear();

            if (root != null)
            {
                Object.Destroy(root.gameObject);
            }
        }

        private static Vector3 HipOffset(WeaponId id)
        {
            // Measured against each gun's exact Unity-space minZ so stocks never clip the 0.1m camera near plane.
            switch (id)
            {
                case WeaponId.Pistol: return new Vector3(0.19f, -0.16f, 0.40f);
                case WeaponId.Smg: return new Vector3(0.20f, -0.18f, 0.46f);
                case WeaponId.Shotgun: return new Vector3(0.20f, -0.18f, 0.54f);
                case WeaponId.Rifle: return new Vector3(0.20f, -0.17f, 0.48f);
                case WeaponId.Rpg: return new Vector3(0.23f, -0.17f, 0.36f);
                case WeaponId.Vape: return new Vector3(0.17f, -0.135f, 0.29f);
                case WeaponId.Sniper: return new Vector3(0.20f, -0.17f, 0.52f);
                case WeaponId.GrenadeLauncher: return new Vector3(0.21f, -0.17f, 0.45f);
                case WeaponId.Widowmaker: return new Vector3(0.24f, -0.21f, 0.37f);
                case WeaponId.Flamethrower: return new Vector3(0.22f, -0.17f, 0.48f);
                case WeaponId.PhysicsGun: return new Vector3(0.22f, -0.18f, 0.39f);
                default: return new Vector3(0.20f, -0.17f, 0.44f);
            }
        }

        private static Vector3 AdsOffset(WeaponId id)
        {
            // Calibrated to exact measured top-of-sights Y & stock minZ of each .ssmesh so the eye (0,0,0)
            // looks cleanly right down the center of the iron sights (or centered PGO-7 RPG / TRG-42 scope) with zero clipping.
            switch (id)
            {
                case WeaponId.Pistol: return new Vector3(0.000f, -0.090f, 0.28f);
                case WeaponId.Smg: return new Vector3(0.000f, -0.126f, 0.43f);
                case WeaponId.Shotgun: return new Vector3(0.000f, -0.105f, 0.56f);
                case WeaponId.Rifle: return new Vector3(0.000f, -0.094f, 0.48f);
                case WeaponId.Rpg: return new Vector3(0.044f, -0.108f, 0.26f);
                case WeaponId.Vape: return new Vector3(0.014f, -0.132f, 0.210f);
                case WeaponId.Sniper: return new Vector3(0.000f, -0.112f, 0.49f);
                case WeaponId.GrenadeLauncher: return new Vector3(0.000f, -0.136f, 0.43f);
                case WeaponId.Widowmaker: return new Vector3(0.14f, -0.17f, 0.35f);
                case WeaponId.Flamethrower: return new Vector3(0.12f, -0.14f, 0.46f);
                case WeaponId.PhysicsGun: return new Vector3(0.16f, -0.15f, 0.37f);
                default: return new Vector3(0.000f, -0.100f, 0.42f);
            }
        }

        private static Vector3 ThirdPersonOffset(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return new Vector3(0.24f, -0.18f, 0.34f);
                case WeaponId.Rpg: return new Vector3(0.28f, -0.05f, 0.18f);
                case WeaponId.Vape: return new Vector3(0.19f, -0.16f, 0.25f);
                case WeaponId.Widowmaker: return new Vector3(0.26f, -0.26f, 0.30f);
                case WeaponId.Flamethrower: return new Vector3(0.24f, -0.22f, 0.32f);
                case WeaponId.PhysicsGun: return new Vector3(0.24f, -0.20f, 0.30f);
                default: return new Vector3(0.25f, -0.20f, 0.28f);
            }
        }
    }
}
