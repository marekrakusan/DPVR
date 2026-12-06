using UnityEngine;

public enum TruckMotion
{
    Stopped,
    Forward,
    Reverse
}

public enum GateMotion
{
    Stopped,
    Opening,
    Closing
}

/// <summary>
/// Provides a quiet, licence-free procedural work ambience and the short
/// feedback sounds used by the parcel and truck-loading interactions.
/// All sounds are 2D so they remain legible from every camera distance.
/// </summary>
[DisallowMultipleComponent]
public sealed class FactoryAudioController : MonoBehaviour
{
    private const int SampleRate = 22050;
    private const float AmbientDuration = 14f;
    // The scene already serializes the public engine volume. Keep a stronger
    // runtime gain here so older saved scenes receive the fuller, louder
    // diesel mix too, without overwriting the user's Inspector setting.
    private const float ForwardEngineGain = 2.5f;
    // Preserve a low, loaded-diesel character even at the higher gain; it
    // should read as a work truck rather than a small petrol car.
    private const float ForwardEnginePitch = 0.95f;

    public bool playAmbientMusic = true;
    [Range(0f, 1f)] public float ambientVolume = 0.045f;
    [Range(0f, 1f)] public float conveyorVolume = 0.10f;
    [Range(0f, 1f)] public float packageCatchVolume = 0.16f;
    [Range(0f, 1f)] public float packageDropVolume = 0.22f;
    [Range(0f, 1f)] public float truckLoadVolume = 0.24f;
    [Range(0f, 1f)] public float truckEngineVolume = 0.48f;
    [Range(0f, 1f)] public float truckReverseBeepVolume = 0.22f;
    [Range(0f, 1f)] public float gateMotorVolume = 0.20f;

    private static FactoryAudioController instance;
    private AudioSource ambientSource;
    private AudioSource conveyorSource;
    private AudioClip conveyorClip;
    private bool conveyorActive;
    private bool conveyorPaused;
    private bool conveyorFading;
    private float conveyorFadeElapsed;
    private bool finaleAudioActive;
    private AudioSource effectsSource;
    private AudioSource truckEngineSource;
    private Coroutine truckEngineFade;
    private AudioSource truckReverseBeepSource;
    private AudioSource gateMotorSource;
    private AudioClip ambienceClip;
    private AudioClip packageCatchClip;
    private AudioClip packageDropClip;
    private AudioClip truckLoadClip;
    private AudioClip truckEngineClip;
    private AudioClip truckReverseBeepClip;
    private AudioClip gateMotorClip;
    private TruckMotion truckMotion = TruckMotion.Stopped;
    private GateMotion gateMotion = GateMotion.Stopped;
    // The truck remains a 2D sound source for legibility, but its engine
    // still fades according to its authored road departure, independent of
    // how far the player has zoomed the camera.
    private float truckDepartureVolumeMultiplier = 1f;

    public static void StartConveyorSound()
    {
        var controller = FindController();
        if (controller == null || controller.conveyorActive ||
            controller.conveyorSource == null || controller.conveyorClip == null) return;
        controller.conveyorSource.clip = controller.conveyorClip;
        controller.conveyorSource.volume = controller.conveyorVolume;
        controller.conveyorSource.Play();
        controller.conveyorActive = true;
        controller.conveyorFading = false;
        controller.conveyorPaused = false;
    }

    public static void FadeOutConveyorSound()
    {
        var controller = FindController();
        if (controller == null || !controller.conveyorActive || controller.conveyorFading) return;
        controller.conveyorFadeElapsed = 0f;
        controller.conveyorFading = true;
    }

    public static void PlayPackageCaught()
    {
        var controller = FindController();
        if (controller != null)
        {
            // Intentionally use the former ground-impact sound for a catch.
            // Keep its original volume together with the sound when swapping
            // the two package feedback cues.
            controller.PlayOneShot(controller.packageDropClip, controller.packageDropVolume);
        }
    }

    public static void PlayTruckLoaded()
    {
        var controller = FindController();
        if (controller != null)
        {
            controller.PlayOneShot(controller.truckLoadClip, controller.truckLoadVolume);
        }
    }

    public static void PlayPackageDropped()
    {
        var controller = FindController();
        if (controller != null)
        {
            controller.PlayOneShot(controller.packageCatchClip, controller.packageCatchVolume);
        }
    }

    public static void BeginFinaleAudio()
    {
        var controller = FindController();
        if (controller == null) return;
        controller.finaleAudioActive = true;
        if (controller.truckEngineFade != null)
        {
            controller.StopCoroutine(controller.truckEngineFade);
            controller.truckEngineFade = null;
        }
        StopSource(controller.truckEngineSource);
        StopSource(controller.truckReverseBeepSource);
        StopSource(controller.ambientSource);
        controller.truckMotion = TruckMotion.Stopped;
    }

    public static void SetTruckMotion(TruckMotion motion)
    {
        var controller = FindController();
        if (controller != null)
        {
            controller.SetTruckMotionInternal(motion);
        }
    }

    public static void StopTruckMotion()
    {
        SetTruckMotion(TruckMotion.Stopped);
    }

    public static void SetGateMotion(GateMotion motion)
    {
        var controller = FindController();
        if (controller != null)
        {
            controller.SetGateMotionInternal(motion);
        }
    }

    /// <summary>
    /// Applies the truck's progress along the outbound road. Zero is the gate
    /// and one is the road end, where the engine is fully silent.
    /// </summary>
    public static void SetTruckDepartureProgress(float progress)
    {
        var controller = FindController();
        if (controller != null)
        {
            controller.SetTruckDepartureProgressInternal(progress);
        }
    }

    private static FactoryAudioController FindController()
    {
        if (instance == null)
        {
            instance = Object.FindAnyObjectByType<FactoryAudioController>();
        }

        return instance;
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        // Older versions of this scene use a camera without an audio listener.
        // The ambience and feedback are 2D, so a single listener here is safe
        // and keeps sound available without changing the user's camera setup.
        if (Object.FindAnyObjectByType<AudioListener>() == null)
        {
            gameObject.AddComponent<AudioListener>();
        }

        ambientSource = CreateSource(true);
        conveyorSource = CreateSource(true);
        conveyorClip = Resources.Load<AudioClip>("Audio/ConveyorFactoryLoop");
        effectsSource = CreateSource(false);
        truckEngineSource = CreateSource(true);
        truckReverseBeepSource = CreateSource(true);
        gateMotorSource = CreateSource(true);
        ambienceClip = CreateWorkAmbience();
        packageCatchClip = CreatePackageCatchClip();
        packageDropClip = CreatePackageDropClip();
        truckLoadClip = CreateTruckLoadClip();
        truckEngineClip = CreateTruckEngineClip();
        truckReverseBeepClip = CreateTruckReverseBeepClip();
        gateMotorClip = CreateGateMotorClip();
    }

    private void Start()
    {
        if (!playAmbientMusic || ambientSource == null || ambienceClip == null)
        {
            return;
        }

        ambientSource.clip = ambienceClip;
        ambientSource.volume = ambientVolume;
        ambientSource.Play();
    }

    private void Update()
    {
        if (!conveyorActive || conveyorSource == null) return;
        var shouldPause = GamePauseOverlay.IsPaused || Time.timeScale <= 0f;
        if (shouldPause != conveyorPaused)
        {
            if (shouldPause) conveyorSource.Pause();
            else conveyorSource.UnPause();
            conveyorPaused = shouldPause;
        }
        if (shouldPause || !conveyorFading) return;

        conveyorFadeElapsed += Time.deltaTime;
        conveyorSource.volume = conveyorVolume * (1f - Mathf.Clamp01(conveyorFadeElapsed / 5f));
        if (conveyorFadeElapsed < 5f) return;
        conveyorSource.Stop();
        conveyorActive = false;
        conveyorFading = false;
    }

    private void OnValidate()
    {
        if (ambientSource != null)
        {
            ambientSource.volume = ambientVolume;
        }

        if (truckEngineSource != null)
        {
            truckEngineSource.volume = truckMotion == TruckMotion.Forward
                ? GetForwardTruckEngineVolume()
                : 0f;
            truckEngineSource.pitch = ForwardEnginePitch;
        }

        if (truckReverseBeepSource != null)
        {
            truckReverseBeepSource.volume = truckReverseBeepVolume;
        }
    }

    private void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
        }

        SetTruckMotionInternal(TruckMotion.Stopped);
        DestroyRuntimeClip(ambienceClip);
        DestroyRuntimeClip(packageCatchClip);
        DestroyRuntimeClip(packageDropClip);
        DestroyRuntimeClip(truckLoadClip);
        DestroyRuntimeClip(truckEngineClip);
        DestroyRuntimeClip(truckReverseBeepClip);
        DestroyRuntimeClip(gateMotorClip);
    }

    private AudioSource CreateSource(bool looping)
    {
        var source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = looping;
        source.spatialBlend = 0f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.priority = looping ? 200 : 120;
        return source;
    }

    private void PlayOneShot(AudioClip clip, float volume)
    {
        if (effectsSource != null && clip != null)
        {
            effectsSource.PlayOneShot(clip, volume);
        }
    }

    private void SetTruckMotionInternal(TruckMotion motion)
    {
        if (finaleAudioActive && motion != TruckMotion.Stopped) return;
        if (truckMotion == motion)
        {
            return;
        }

        truckMotion = motion;
        if (motion == TruckMotion.Forward)
        {
            if (truckEngineFade != null)
            {
                StopCoroutine(truckEngineFade);
                truckEngineFade = null;
            }
            StopSource(truckReverseBeepSource);
            PlayLoop(
                truckEngineSource,
                truckEngineClip,
                GetForwardTruckEngineVolume(),
                ForwardEnginePitch);
            return;
        }

        if (motion == TruckMotion.Reverse)
        {
            // Reverse uses only the required safety warning so its beeping
            // remains clean and clearly recognisable.
            FadeOutTruckEngine();
            PlayLoop(truckReverseBeepSource, truckReverseBeepClip, truckReverseBeepVolume);
            return;
        }

        FadeOutTruckEngine();
        StopSource(truckReverseBeepSource);
    }

    private void FadeOutTruckEngine()
    {
        if (truckEngineSource == null || !truckEngineSource.isPlaying) return;
        if (!isActiveAndEnabled)
        {
            StopSource(truckEngineSource);
            return;
        }
        if (truckEngineFade != null) StopCoroutine(truckEngineFade);
        truckEngineFade = StartCoroutine(FadeOutTruckEngineRoutine());
    }

    private System.Collections.IEnumerator FadeOutTruckEngineRoutine()
    {
        const float duration = 0.15f;
        var startVolume = truckEngineSource.volume;
        var elapsed = 0f;
        while (elapsed < duration && truckEngineSource != null)
        {
            yield return null;
            if (truckEngineSource == null) yield break;
            elapsed += Time.deltaTime;
            truckEngineSource.volume = startVolume * (1f - Mathf.Clamp01(elapsed / duration));
        }
        StopSource(truckEngineSource);
        truckEngineFade = null;
    }

    private void SetGateMotionInternal(GateMotion motion)
    {
        if (gateMotion == motion)
        {
            return;
        }

        gateMotion = motion;
        if (motion == GateMotion.Stopped)
        {
            StopSource(gateMotorSource);
            return;
        }

        PlayLoop(gateMotorSource, gateMotorClip, gateMotorVolume,
            motion == GateMotion.Closing ? 0.88f : 1.04f);
    }

    private void SetTruckDepartureProgressInternal(float progress)
    {
        // SmoothStep makes the truck remain fully present just outside the
        // gate, then lets the sound recede gradually along the long road.
        truckDepartureVolumeMultiplier = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(progress));

        if (truckEngineSource != null && truckEngineSource.isPlaying)
        {
            truckEngineSource.volume = truckMotion == TruckMotion.Forward
                ? GetForwardTruckEngineVolume()
                : 0f;
        }
    }

    private float GetForwardTruckEngineVolume()
    {
        // Clamp the near-field level before applying the departure fade, so
        // increasing the gain does not delay or flatten the fade-out curve.
        return Mathf.Clamp01(truckEngineVolume * ForwardEngineGain) * truckDepartureVolumeMultiplier;
    }

    private static void PlayLoop(AudioSource source, AudioClip clip, float volume, float pitch = 1f)
    {
        if (source == null || clip == null)
        {
            return;
        }

        source.clip = clip;
        source.volume = volume;
        source.pitch = pitch;
        if (!source.isPlaying)
        {
            source.Play();
        }
    }

    private static void StopSource(AudioSource source)
    {
        if (source != null && source.isPlaying)
        {
            source.Stop();
        }
    }

    private static AudioClip CreateWorkAmbience()
    {
        var sampleCount = Mathf.CeilToInt(AmbientDuration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var slowPad = Mathf.Sin(time * Mathf.PI * 2f * 73.4f) * 0.34f +
                          Mathf.Sin(time * Mathf.PI * 2f * 110.0f) * 0.18f +
                          Mathf.Sin(time * Mathf.PI * 2f * 146.8f) * 0.12f;
            var movement = 0.76f + 0.24f * Mathf.Sin(time * Mathf.PI * 2f / 7f);
            var beatTime = Mathf.Repeat(time, 1.25f);
            var mechanicalPulse = Mathf.Exp(-beatTime * 6.2f) *
                                  Mathf.Sin(time * Mathf.PI * 2f * 47f) * 0.20f;
            var tickTime = Mathf.Repeat(time + 0.19f, 2.5f);
            var lightTick = Mathf.Exp(-tickTime * 18f) *
                            Mathf.Sin(time * Mathf.PI * 2f * 680f) * 0.045f;
            samples[index] = Mathf.Clamp((slowPad * movement + mechanicalPulse + lightTick) * 0.16f, -0.45f, 0.45f);
        }

        var clip = AudioClip.Create("Factory_Work_Ambience", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreatePackageCatchClip()
    {
        const float duration = 0.11f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var envelope = Mathf.Exp(-time * 25f);
            var frequency = Mathf.Lerp(980f, 520f, time / duration);
            samples[index] = Mathf.Sin(time * Mathf.PI * 2f * frequency) * envelope * 0.42f;
        }

        var clip = AudioClip.Create("Package_Catch_Click", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreatePackageDropClip()
    {
        const float duration = 0.22f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var envelope = Mathf.Exp(-time * 16f);
            var cardboardThud = Mathf.Sin(time * Mathf.PI * 2f * 118f) * 0.48f;
            var rattle = Mathf.Sin(time * Mathf.PI * 2f * 970f) * 0.11f +
                         Mathf.Sin(time * Mathf.PI * 2f * 1430f) * 0.06f;
            samples[index] = Mathf.Clamp((cardboardThud + rattle) * envelope, -0.58f, 0.58f);
        }

        var clip = AudioClip.Create("Package_Ground_Drop", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreateTruckLoadClip()
    {
        const float duration = 0.34f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var firstThud = Mathf.Exp(-time * 10f) * Mathf.Sin(time * Mathf.PI * 2f * 92f);
            var secondTime = time - 0.13f;
            var secondThud = secondTime > 0f
                ? Mathf.Exp(-secondTime * 15f) * Mathf.Sin(secondTime * Mathf.PI * 2f * 118f)
                : 0f;
            samples[index] = Mathf.Clamp((firstThud * 0.46f + secondThud * 0.34f), -0.65f, 0.65f);
        }

        var clip = AudioClip.Create("Truck_Load_Thud", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreateTruckEngineClip()
    {
        // All frequencies below complete a whole number of cycles in 2.5 s.
        // The generated clip can therefore loop without an audible crack.
        const float duration = 2.5f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            // The engine needs a slightly uneven, low-frequency exhaust
            // character: a smooth sine reads as an electric motor, while
            // short cylinder bursts make a small work truck sound diesel.
            const float firingFrequency = 24f;
            var firingPhase = Mathf.Repeat(time * firingFrequency, 1f);
            // Unlike an exponential reset, this envelope is continuous where
            // the loop joins. It retains individual exhaust pulses without
            // producing a click or crackle at the wrap point.
            var cylinderBurst = Mathf.Pow(
                0.5f + 0.5f * Mathf.Cos((firingPhase - 0.16f) * Mathf.PI * 2f),
                5.5f);
            var rumble = Mathf.Sin(time * Mathf.PI * 2f * 30f) * 0.35f +
                         Mathf.Sin(time * Mathf.PI * 2f * 60f) * 0.20f +
                         Mathf.Sin(time * Mathf.PI * 2f * 90f) * 0.085f;
            var exhaustChug = Mathf.Sin(time * Mathf.PI * 2f * 48f) * cylinderBurst * 0.34f +
                             Mathf.Sin(time * Mathf.PI * 2f * 96f) * cylinderBurst * 0.11f;
            // The very deep rumble is difficult to hear on laptop speakers.
            // Add restrained upper diesel harmonics so the louder engine
            // stays audible without needing to clip or distort the signal.
            var enginePresence = Mathf.Sin(time * Mathf.PI * 2f * 192f) * cylinderBurst * 0.14f +
                                 Mathf.Sin(time * Mathf.PI * 2f * 288f) * cylinderBurst * 0.075f;
            var slowPulse = Mathf.Sin(time * Mathf.PI * 2f * 2f) * 0.035f;
            samples[index] = Mathf.Clamp(
                (rumble + exhaustChug + enginePresence + slowPulse) * 0.95f,
                -0.95f,
                0.95f);
            // Silence the loop boundary briefly to avoid clicks at startup and wraparound.
            const float edgeFadeSeconds = 0.02f;
            var edgeFade = Mathf.Min(1f, time / edgeFadeSeconds,
                (sampleCount - 1 - index) / (SampleRate * edgeFadeSeconds));
            samples[index] *= Mathf.Clamp01(edgeFade);
        }

        var clip = AudioClip.Create("Truck_Forward_Engine", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreateTruckReverseBeepClip()
    {
        // Reverse runs at 80% of its prior tempo, matching the truck's new
        // 20% slower reversing movement.
        const float duration = 1.25f;
        const float beepCycle = 0.625f;
        const float beepDuration = 0.2375f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var beepPhase = Mathf.Repeat(time, beepCycle);
            var inBeep = beepPhase < beepDuration;
            var envelope = inBeep ? Mathf.Sin(beepPhase / beepDuration * Mathf.PI) : 0f;
            samples[index] = Mathf.Sin(time * Mathf.PI * 2f * 1184f) * envelope * 0.28f;
        }

        var clip = AudioClip.Create("Truck_Reverse_Beep", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreateGateMotorClip()
    {
        // A fully periodic motor avoids a faint snap if the gate stays in
        // motion for longer than one loop.
        const float duration = 2f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var meshPhase = Mathf.Repeat(time * 12f, 1f);
            var tooth = Mathf.Pow(
                0.5f + 0.5f * Mathf.Cos((meshPhase - 0.12f) * Mathf.PI * 2f),
                4f);
            var motor = Mathf.Sin(time * Mathf.PI * 2f * 96f) * 0.15f +
                        Mathf.Sin(time * Mathf.PI * 2f * 192f) * 0.06f;
            var rattle = Mathf.Sin(time * Mathf.PI * 2f * 324f) * 0.018f +
                         Mathf.Sin(time * Mathf.PI * 2f * 516f) * 0.010f;
            samples[index] = Mathf.Clamp((motor + tooth * 0.13f + rattle) * 0.66f, -0.42f, 0.42f);
        }

        var clip = AudioClip.Create("Rolling_Gate_Motor", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static void DestroyRuntimeClip(AudioClip clip)
    {
        if (clip != null)
        {
            Object.Destroy(clip);
        }
    }
}
