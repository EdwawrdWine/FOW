using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;

namespace FOW
{
    public abstract class FogOfWarRevealer : MonoBehaviour
    {
        #region 数据
        [Tooltip("视野半径")]
        [FormerlySerializedAs("ViewRadius")]
        [SerializeField] protected float viewRadius = 15;
        [SerializeField] protected float softenDistance = 3;
        [SerializeField] private float innerSoftenAngle = 5;
        [Tooltip("无遮挡视野半径")]
        [SerializeField] protected float unobscuredRadius = 1f;
        [SerializeField] protected float unobscuredSoftenDistance = .25f;
        
        [SerializeField] protected float visionHeight = 3;
        [SerializeField] protected float visionHeightSoftenDistance = 1.5f;
        [Tooltip("视野角度")]
        [SerializeField] protected float viewAngle = 360;//视野角
        [SerializeField] protected float opacity = 1;

        [SerializeField] public float EyeOffset = 0;//视野偏移
        [SerializeField] public float ShaderEyeOffset = 0;//Shader视野偏移

        [SerializeField] public bool StartRevealerAsStatic = false;

        [FormerlySerializedAs("RevealHiderInFadeOutZonePercentage")]
        [SerializeField] protected float revealHiderInFadeOutZonePercentage = .5f;
        [SerializeField] protected int MaxHidersSampledPerFrame = 50;
        [Tooltip("Sets the hider ray origin at the hiders height")]
        [FormerlySerializedAs("CalculateHidersAtHiderHeight")]
        [SerializeField] public bool SetHiderRayOriginToHidersHeight = false;
        [Tooltip("Sets the hider ray destination at this revealers height")]
        [FormerlySerializedAs("SampleHidersAtRevealerHeight")]
        [SerializeField] public bool SetHiderRayDestinationToRevealersHeight = true;

        [Tooltip("启用障碍物遮挡")]
        [SerializeField] protected bool useOcclusion = false;
        [Tooltip("添加拐角")]
        [SerializeField] protected bool addCorners = false;
        #endregion

        #region 公共属性
        //这里是公共属性，暴露在外。括号内的才是存值的变量。get外部读取返回私有变量;set外部赋值先存值，后调用方法更改设置
        public float ViewRadius { get { return viewRadius; } set { viewRadius = value; RevealerValuesChanged(); } }
        public float SoftenDistance { get { return softenDistance; } set { softenDistance = value; RevealerValuesChanged(); } }

        public float InnerSoftenAngle { get { return innerSoftenAngle; } set { innerSoftenAngle = value; RevealerValuesChanged(); } }

        public float UnobscuredRadius { get { return unobscuredRadius; } set { unobscuredRadius = value; RevealerValuesChanged(); } }
        public float UnobscuredSoftenDistance { get { return unobscuredSoftenDistance; } set { unobscuredSoftenDistance = value; RevealerValuesChanged(); } }

        public float VisionHeight { get { return visionHeight; } set { visionHeight = value; RevealerValuesChanged(); } }
        public float VisionHeightSoftenDistance { get { return visionHeightSoftenDistance; } set { visionHeightSoftenDistance = value; RevealerValuesChanged(); } }

        public float ViewAngle { get { return viewAngle; } set { viewAngle = value; RevealerValuesChanged(); } }

        public float Opacity { get { return opacity; } set { opacity = value; RevealerValuesChanged(); } }

        //public float RevealHiderInFadeOutZonePercentage { get { return revealHiderInFadeOutZonePercentage; } set { revealHiderInFadeOutZonePercentage = value; RevealerValuesChanged(); } }

        public bool UseOcclusion { get { return useOcclusion; } set { useOcclusion = value; RevealerValuesChanged(); } }
        public bool AddCorners { get { return addCorners; } set { addCorners = value; RevealerValuesChanged(); } }

        #endregion

        #region 运行时变量

        /// <summary>
        /// When a hider becomes seen or unseen by this revealer, this will be invoked. First parameter is the hider in question, Second parameter is the hiders visibility.
        /// </summary>
        public event Action<FogOfWarHider, bool> OnHiderVisibilityChanged;
        [NonSerialized] public HiderRevealer HiderSeeker;

        [NonSerialized] public int RevealerArrayPosition;//观察者索引，在Active数组中
        [NonSerialized] public int RevealerGPUDataPosition;//缓冲区数据索引

        [NonSerialized] public bool CurrentlyStaticRevealer = false;

        protected FogOfWarWorld.RevealerInfoStruct RevealerInfoStruct;//视野信息
        protected FogOfWarWorld.RevealerDataStruct RevealerDataStruct;//状态信息
        protected bool IsRegistered = false;//是否已注册

        [NonSerialized] public int NumberOfPoints;//视野段数
        [NonSerialized] public float2[] OutputDirections;
        [NonSerialized] public float[] OutputDistances;


        protected Transform CachedTransform;//存储transform

        protected float3 EyePosition;
        protected float2 RevealerPosition = new float2();
        protected float RevealerHeightPosition;
        #endregion

        #region Unity生命周期

        private void OnEnable()
        {
            RegisterRevealer();
        }

        private void OnDisable()
        {
            DeregisterRevealer();
            CleanupRevealer();
        }

        private void OnDestroy()
        {
            //设HiderVisibility为null
            OnHiderVisibilityChanged = null;
        }

        private void OnValidate()
        {
            if (!Application.isPlaying)
            {
                return;
            }
            if (!IsRegistered)
            {
                return;
            }
            RevealerValuesChanged();
        }
        #endregion

        #region Revealer/Hider操作
        public void RevealHiders()
        {
            //TODO:完成判断空间加速，选Hash方法或Legacy方法，暂时用Legacy
            //if (FogOfWarWorld.instance.UseSpatialAcceleration)
            //    ProcessHidersSpatialHash();
            //else
                ProcessHidersLegacy();
        }
        protected abstract bool CanSeeHider(FogOfWarHider hider, float2 hiderPosition);
        //TODO：分析
        protected int lastHiderIndex;
        void ProcessHidersLegacy()
        {
            FogOfWarHider hiderInQuestion;//当前要处理的Hider

            //foreach (FogOfWarHider hiderInQuestion in FogOfWarWorld.HidersList)
            //for循环帧限流
            for (int i = 0; i < math.min(MaxHidersSampledPerFrame, FogOfWarWorld.NumActiveHiders); i++)
            {
                //循环索引轮转
                lastHiderIndex = (lastHiderIndex + 1) % FogOfWarWorld.NumActiveHiders;
                //获取当前处理的Hider实例
                hiderInQuestion = FogOfWarWorld.ActiveHiders[lastHiderIndex];
                //核心，判断当前Hider能否被看到
                bool seen = CanSeeHider(hiderInQuestion, FogOfWarRevealer3D.Projection.Project(hiderInQuestion.SamplePoints[0].position));
                //状态变化时触发，判断有无状态改变，改变就加入或移出可见Hider数组，返回true
                if (HiderSeeker.ProcessSeen(hiderInQuestion, seen))
                    OnHiderVisibilityChanged?.Invoke(hiderInQuestion, seen);
            }
        }
        //可见Hider失活时
        public void OnSeenHiderDeactivated(FogOfWarHider hider)
        {
            // 检查事件是否有注册方法
            if (OnHiderVisibilityChanged == null)
            {
                Debug.LogWarning("OnHiderVisibilityChanged 无注册的处理方法！");
            }
            OnHiderVisibilityChanged?.Invoke(hider, false);
        }

        protected abstract void SetupOnRegister();
        //注册
        public void RegisterRevealer()
        {
            CachedTransform = this.transform;
            //设Revealer是否为静态
            if (StartRevealerAsStatic)
            {
                SetRevealerAsStatic(true);
            }
            else
            {
                SetRevealerAsStatic(false);
            }
            NumberOfPoints = 0;
            if (FogOfWarWorld.instance == null)
            {
                if (!FogOfWarWorld.RevealersToRegister.Contains(this))
                {
                    FogOfWarWorld.RevealersToRegister.Add(this);
                }
                return;
            }
            if (IsRegistered)
            {
                Debug.Log("已经注册过了");
                return;
            }
            //HiderSeeker实例化
            if (HiderSeeker == null)
            {
                HiderSeeker = new HiderRevealer();
                HiderSeeker.OnHiderDeactivated += OnSeenHiderDeactivated;
            }

            int maxPossibleSegments = FogOfWarWorld.instance.MaxPossibleSegmentPerRevaler;
            OutputDirections = new float2[maxPossibleSegments];//分配段方向向量Raycast中会用
            OutputDistances = new float[maxPossibleSegments];//段距离

            //TODO:实例化空间加速桶

            IsRegistered = true;
            RevealerGPUDataPosition = FogOfWarWorld.instance.RegisterRevealer(this);
            RevealerInfoStruct = new FogOfWarWorld.RevealerInfoStruct();
            RevealerDataStruct = new FogOfWarWorld.RevealerDataStruct();

            SetupOnRegister();//实例化射线数组，和边缘细化数据

            RevealerValuesChanged();

            ManualCalculateLineOfSight();
        }

        public void DeregisterRevealer()
        {
            if (FogOfWarWorld.instance == null)
            {
                if (FogOfWarWorld.RevealersToRegister.Contains(this))
                {
                    FogOfWarWorld.RevealersToRegister.Remove(this);
                }
                return;
            }
            if (!IsRegistered)
            {
                return;
            }

            //清理HiderSeeker
            HiderSeeker.ClearRevealedList();
            IsRegistered = false;
            FogOfWarWorld.instance.DeRegisterRevealer(this);
            //TODO:空间加速移除当前Revealer
        }

        protected virtual void CleanupRevealer()
        {

        }
        #endregion

        #region 用户函数
        public void SetRevealerAsStatic(bool IsStatic)
        {
            if (IsRegistered)
            {
                //判断当前是否是动态，是否要变成静态
                if (CurrentlyStaticRevealer && !IsStatic)
                    FogOfWarWorld.numDynamicRevealers++;
                else if (!CurrentlyStaticRevealer && IsStatic)
                    FogOfWarWorld.numDynamicRevealers--;
            }

            CurrentlyStaticRevealer = IsStatic;
        }

        public void ManualCalculateLineOfSight()
        {
            LineOfSightPhase1();
            LineOfSightPhase2();
        }

        #endregion

        protected bool CircleIsComplete;//是否360
        [NonSerialized] public float TotalRevealerRadius;//总Revealer视野半径
        protected float currentInnerSoftenAmount;

        protected float hiderSightDist;//Hider可视距离
        protected float hiderSightDistSq;
        protected float unobscuredHiderSightDist;//不遮挡Hider可视距离
        protected float unobscuredHiderSightDistSq;
        protected float hiderHeightSightDist;//Hider可见高度
        protected float halfViewAngle;
        protected float cosHalfViewAngle;
        //预计算所有视野能看多远的关键距离。算最大视野半径;算可视Hider距离;算无遮挡可视Hider距离;存成普通距离和平方距离备用
        public virtual void SetCachedRayDistance()
        {
            TotalRevealerRadius = viewRadius;//真正最大视野范围
            currentInnerSoftenAmount = 0;//视野内部软化
            //判断软化，加软化距离
            if (FogOfWarWorld.UsingSoftening)
            {
                TotalRevealerRadius += softenDistance;
                currentInnerSoftenAmount = innerSoftenAngle;
            }

            RevealerDataStruct.RevealerTotalVisionRadius = TotalRevealerRadius;

            //计算Hider可视距离
            hiderSightDist = viewRadius;
            //启用软化的距离
            if (FogOfWarWorld.UsingSoftening)
            {
                hiderSightDist += revealHiderInFadeOutZonePercentage * softenDistance;
            }
            //计算无遮挡区域的Hider可见距离
            //判断是否启用遮挡，不启用就是普通视野距离
            if (useOcclusion)
            {
                //启用遮挡的无遮挡事视野距离
                unobscuredHiderSightDist = math.abs(unobscuredRadius);
                if (FogOfWarWorld.UsingSoftening)
                    unobscuredHiderSightDist += revealHiderInFadeOutZonePercentage * unobscuredSoftenDistance;
            }
            else
            {
                unobscuredHiderSightDist = hiderSightDist;
            }

            unobscuredHiderSightDistSq = unobscuredHiderSightDist * unobscuredHiderSightDist;

            hiderSightDist = math.max(hiderSightDist, unobscuredHiderSightDist);
            hiderSightDistSq = hiderSightDist * hiderSightDist;

            hiderHeightSightDist = visionHeight;
            //判断是否使用软化，否则加上高度软化
            if (FogOfWarWorld.UsingSoftening)
                hiderHeightSightDist += revealHiderInFadeOutZonePercentage * visionHeightSoftenDistance;

        }

        //sends data to FogOfWarWorld to be uploaded to the shader
        //设定Data，并上传DataBuffer
        protected void ApplyData()
        {
            RevealerDataStruct.RevealerPosition = RevealerPosition;
            RevealerDataStruct.RevealerHeight = RevealerHeightPosition;//后半段因为是0，暂时不用 + ShaderEyeOffset
            RevealerDataStruct.NumSegments = NumberOfPoints;//暂时一直为0，因为圆形视野

            FogOfWarWorld.instance.UpdateRevealerData(RevealerGPUDataPosition, RevealerDataStruct, NumberOfPoints, OutputDirections, OutputDistances);
            //TODO:上传数据到空间加速桶
        }

        //更改RevealerInfo的值
        protected virtual void RevealerValuesChanged()
        {
            if (!IsRegistered)
            {
                return;
            }

            CircleIsComplete = Mathf.Approximately(viewAngle, 360);
            halfViewAngle = viewAngle / 2;
            SetCachedRayDistance();

            cosHalfViewAngle = math.cos(math.radians(halfViewAngle));

            RevealerInfoStruct.StartIndex = RevealerGPUDataPosition * FogOfWarWorld.instance.MaxPossibleSegmentPerRevaler;

            RevealerInfoStruct.RevealerVisionRadius = viewRadius;
            RevealerInfoStruct.RevealerVisionRadiusFade = softenDistance;

            RevealerInfoStruct.innerSoftenThreshold = math.sin(math.radians(innerSoftenAngle));
            RevealerInfoStruct.invInnerSoftenThreshold = 1 / RevealerInfoStruct.innerSoftenThreshold;

            RevealerInfoStruct.UnobscuredRadius = unobscuredRadius;
            RevealerInfoStruct.UnobscuredSoftenRadius = unobscuredSoftenDistance;

            RevealerInfoStruct.VisionHeight = visionHeight;
            RevealerInfoStruct.VisionHeightFade = visionHeightSoftenDistance;
            RevealerInfoStruct.Opacity = opacity;

            RevealerInfoStruct.UseOcclusion = (useOcclusion ? 1 : 0);

            FogOfWarWorld.instance.UpdateRevealerInfo(RevealerGPUDataPosition, RevealerInfoStruct);//Info传入InfoBuffer
        }

        public abstract float3 GetEyePosition();
        protected abstract void SetPositionAndHeight();
        protected abstract void SetCachedForward();//缓存物体前方向和投影前方向
        protected abstract float GetEyeRotation();//得到Eye旋转角度

        protected abstract void IterationOne(float firstAngle, float angleStep);

        [NonSerialized] public float3 ForwardVectorCached;//物体前方向向量
        protected float2 ForwardVectorProjectedCached;//投影向量
        public virtual void LineOfSightPhase1()
        {
            //设定视野位置;设置位置，高度;numberofpoints = 0
            EyePosition = GetEyePosition();
            SetPositionAndHeight();

            NumberOfPoints = 0;
        }
        public abstract float3 DirFromAngle(float angleInDegrees);//角度->3D方向向量,调用3D中projection
        public virtual void LineOfSightPhase2()
        {
            
        }



        //计算射线方法类
        [BurstCompile]
        internal static class FogMath2D
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static float DistanceSq(float2 a, float2 b)
            {
                float dx = a.x - b.x;
                float dy = a.y - b.y;
                return dx * dx + dy * dy;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static float SignedAngleDeg(float2 a, float2 b)
            {
                a = math.normalize(a);
                b = math.normalize(b);
                float s = a.x * b.y - a.y * b.x;
                float c = math.dot(a, b);
                return math.degrees(math.atan2(s, c));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static float2 NormalRotate90(float2 v)
            {
                return new float2(-v.y, v.x);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static bool Approximately(float a, float b)
            {
                return math.abs(b - a) < math.max(0.000001f * math.max(math.abs(a), math.abs(b)), math.EPSILON * 8f);
            }

            //next point prediction

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static float SinAngleC(float2 rotatedNormalUnit, float2 dirUnit, float sStep, float cStep)
            {
                float2 md = -dirUnit;

                float cosPhi = rotatedNormalUnit.x * md.x + rotatedNormalUnit.y * md.y;
                float sinPhi = rotatedNormalUnit.x * md.y - rotatedNormalUnit.y * md.x;

                return math.mad(sinPhi, cStep, cosPhi * sStep);
                //return sinPhi * cStep + cosPhi * sStep;
            }
            //猜测下一个点，基于当前点和法线预测下一条射线会击中哪里
            [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low, OptimizeFor = OptimizeFor.Performance)]
            public static void PredictNextPoint(in float2 point, in float2 normalUnit, in float2 dirUnit, float distance, float sStep, float cStep, out float2 result)
            {
                float2 rotatedNormalUnit = NormalRotate90(normalUnit);
                float sinAngleC = SinAngleC(rotatedNormalUnit, dirUnit, sStep, cStep);
                float nextDist = (distance * sStep) / sinAngleC;
                //result = point + rotatedNormalUnit * nextDist;
                result = math.mad(rotatedNormalUnit, nextDist, point);//乘加得到下一个点位置
            }

            //old method. keeping here for reference.
            //[MethodImpl(MethodImplOptions.AggressiveInlining)]
            //public static float2 PredictNextPointOldMethod(float2 point, float2 normalUnit, float2 dirUnit, float distance, float AngleStep)
            //{
            //    //rotated normal is parallel to the surface we hit
            //    float2 RotatedNormal = NormalRotate90(normalUnit);
            //    float AngleA = SignedAngleDeg(RotatedNormal, -dirUnit);
            //    float angleC = 180 - (AngleA + AngleStep);
            //    float nextDist = (distance * math.sin(math.radians(AngleStep))) / Mathf.Sin(math.radians(angleC));
            //    return point + (RotatedNormal * nextDist);
            //}

            //通过击中点判断是否需要细分
            [BurstCompile]
            public static void CheckIterateCondition(
                in float2 currentPoint,
                in float2 expectedPoint,
                in float2 currentNormal,
                in float2 previousNormal,
                bool currentHit,
                bool previousHit,
                float cosDouble,
                float edgeDstThresholdSq,
                bool addCorners,
                out bool shouldIterate)
            {
                const float signEps = 1e-8f;

                if (previousHit != currentHit)
                {
                    shouldIterate = true;
                    return;
                }

                bool distanceCondition = math.distancesq(currentPoint, expectedPoint) >= edgeDstThresholdSq;
                if (distanceCondition)
                {
                    shouldIterate = true;
                    return;
                }

                bool angleCondition = math.dot(currentNormal, previousNormal) < cosDouble;

                if (!addCorners && angleCondition)
                {
                    float crossZ = currentNormal.x * previousNormal.y - currentNormal.y * previousNormal.x;
                    bool positiveAngle = crossZ > signEps;
                    shouldIterate = !positiveAngle;
                    return;
                }

                shouldIterate = angleCondition;
            }
            //判断新老射线是否在同一连续平面，检查距离突变，法线，命中状态改变
            [BurstCompile]
            public static void CheckEdgeMismatch(
                in float2 segmentPoint,
                in float2 segmentDirection,
                in float2 edgeNormal,
                float segmentRadius,
                float segmentAngle,
                bool segmentDidHit,
                float currentAngle,
                in float2 rayPoint,
                in float2 rayNormal,
                bool rayHit,
                float cosDouble,
                float edgeDstThresholdSq,
                out bool mismatch,
                out float2 nextPoint)
            {
                float delta = currentAngle - segmentAngle;
                float sDelta, cDelta;
                math.sincos(math.radians(delta), out sDelta, out cDelta);

                PredictNextPoint(segmentPoint, edgeNormal, segmentDirection, segmentRadius, sDelta, cDelta, out nextPoint);

                bool angleBad = math.dot(edgeNormal, rayNormal) < cosDouble;
                bool pointsFar = math.distancesq(nextPoint, rayPoint) >= edgeDstThresholdSq;

                mismatch = segmentDidHit != rayHit | angleBad | pointsFar;
            }
        }
    }
}
