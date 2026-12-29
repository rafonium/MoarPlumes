using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace MoarPlumes.Burst
{
    public enum BurstModifierMode : byte
    {
        Replace = 0,
        Add = 1,
        Subtract = 2,
        Multiply = 3
    }

    public enum BurstValueKind : byte
    {
        Float = 0,
        Color = 1,
        Vector3 = 2
    }

    public enum BurstIntegratorKind : byte
    {
        MaterialFloat = 0,
        MaterialColor = 1,
        TransformScale = 2,
        TransformPosition = 3,
        TransformRotation = 4,
        LightIntensity = 5,
        LightRange = 6,
        LightSpotAngle = 7,
        LightColor = 8
    }

    public enum BurstNoiseType : byte
    {
        Random = 0,
        Perlin = 1
    }

    public enum BurstDirtyOpKind : byte
    {
        SetMaterialFloat = 0,
        SetMaterialColor = 1,
        SetLocalScale = 2,
        SetLocalPosition = 3,
        SetLocalEulerAngles = 4,
        SetRendererEnabled = 5,
        SetLightEnabled = 6,
        SetLightIntensity = 7,
        SetLightRange = 8,
        SetLightSpotAngle = 9,
        SetLightColor = 10,
        SetTextureOffset = 11
    }

    /// <summary>
    /// Double-precision cubic polynomial segment identical to Waterfall's FastFloatCurve.Range:
    /// value(t) = (float)(d + t * (c + t * (b + t * a))).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstCurveRange
    {
        public double A;
        public double B;
        public double C;
        public double D;
        public float MinTime;
        private float _pad;
    }

    /// <summary>
    /// Flat curve header referencing a slice inside the global BurstCurveRange arena.
    /// RangeCount == 0 encodes a constant curve returning FirstValue with 0 iterations.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstCurveHeader
    {
        public int RangeOffset;
        public int RangeCount;
        public float FirstTime;
        public float LastTime;
        public float FirstValue;
        public float LastValue;
    }

    /// <summary>
    /// Unmanaged state for a Waterfall RandomnessController evaluated natively in Burst.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstRandomController
    {
        public int ControllerValueOffset;
        public ulong ControllerMask;
        public float RangeMin;
        public float RangeMax;
        public float Seed;
        public float SpeedX;
        public float SpeedY;
        public float Scale;
        public float Minimum;
        public uint RngState;
        public byte NoiseType;
        public byte Overridden;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Flattened descriptor for a single EffectModifier_Float / Color / Vector3.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstModifierDesc
    {
        public int Curve0;
        public int Curve1;
        public int Curve2;
        public int Curve3;
        public int ControllerValueOffset;
        public int ControllerValueCount;
        public int RandomValueOffset;
        public float RandomnessScale;
        public ulong PrimaryControllerMask;
        public int CachedOutputOffset;
        public byte Mode;
        public byte ValueKind;
        public byte UseRandomness;
        public byte PerInstanceCache;
    }

    /// <summary>
    /// Flattened descriptor for a supported EffectIntegrator (Float, Color, Scale, Pos, Rot, LightFloat, LightColor).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstIntegratorDesc
    {
        public int EffectIndex;
        public int TransformGroupId;
        public int ModStart;
        public int ModCount;
        public int InstanceCount;
        public int TargetHandleOffset;
        public int InitialValueOffset;
        public int LastValueOffset;
        public int EnabledStateOffset;
        public ulong UsedControllerMask;
        public float LightScaleX;
        public byte Kind;
        public byte TestIntensity;
        public byte HasRandoms;
        public byte HasAppliedOnce;
        public byte Active;
        private byte _pad0;
        private byte _pad1;
        private byte _pad2;
    }

    /// <summary>
    /// Flattened descriptor for an EffectUVScrollModifier.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstUVScrollDesc
    {
        public int EffectIndex;
        public int TransformGroupId;
        public int CurveX;
        public int CurveY;
        public int ControllerValueOffset;
        public int InstanceCount;
        public int TargetHandleOffset;
        public int StateOffset;
        public byte HasController;
        private byte _pad0;
        private byte _pad1;
        private byte _pad2;
    }

    /// <summary>
    /// Flattened descriptor for one compiled ModuleWaterfallFX inside the global arena.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstModuleDesc
    {
        public int RandomStart;
        public int RandomCount;
        public int IntensityStart;
        public int IntensityCount;
        public int OtherStart;
        public int OtherCount;
        public int UvStart;
        public int UvCount;
        public int TransformGroupBase;
        public int TransformGroupCount;
        public byte AlwaysVisible;
        public byte HasFallback;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Per-active-module input submitted to the single global Burst batch call each frame.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstModuleFrameInput
    {
        public int ModuleIndex;
        public ulong AwakeControllerMask;
        public float DeltaTime;
        public float SimTime;
        public byte ForceAllAwake;
        public byte EvaluateRandomness;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Per-active-module result returned by the single global Burst batch call.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstModuleFrameOutput
    {
        public ulong FinalAwakeMask;
        public int DirtyWritesEmitted;
        public byte AnyVisible;
        public byte WokeAllControllers;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Compact dirty-write command emitted by Burst ONLY when a value actually changes beyond epsilon.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstDirtyWrite
    {
        public int TargetHandle;
        public float X;
        public float Y;
        public float Z;
        public float W;
        public byte OpKind;
        public byte BoolVal;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Global scalar parameters for the batch kernel.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstBatchParams
    {
        public float MinimumEffectIntensity;
        public float MinimumLightIntensity;
        public float Epsilon;
        public byte RandomControllersAwake;
        private byte _pad0;
        private byte _pad1;
        private byte _pad2;
    }

    /// <summary>
    /// Input record for AVX2 render-queue depth calculation.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstQueueItem
    {
        public float3 BoundsCenter;
        public float3 TransformPos;
        public int LastQueue;
        public byte Enabled;
        public byte AddIntensityOffset;
        private byte _pad0;
        private byte _pad1;
    }

    /// <summary>
    /// Output dirty queue update emitted only when NewQueue != LastQueue.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BurstQueueWrite
    {
        public int ItemIndex;
        public int NewQueue;
    }
}
