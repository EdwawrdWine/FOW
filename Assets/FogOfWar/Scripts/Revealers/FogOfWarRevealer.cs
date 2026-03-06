using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace FOW
{
    public abstract class FogOfWarRevealer : MonoBehaviour
    {
        [SerializeField] protected float viewRadius = 15;
        [SerializeField] protected float softenDistance = 3;
        [SerializeField] private float innerSoftenAngle = 5;

        [SerializeField] protected float unobscuredRadius = 1f;
        [SerializeField] protected float unobscuredSoftenDistance = .25f;

        [SerializeField] protected float visionHeight = 3;
        [SerializeField] protected float visionHeightSoftenDistance = 1.5f;
        
        [SerializeField] protected float viewAngle = 360;//视野角
        [SerializeField] protected float opacity = 1;

        [SerializeField] public float EyeOffset = 0;//视野偏移

        [SerializeField] public bool StartRevealerAsStatic = false;

        [SerializeField] protected bool useOcclusion = false;
        [SerializeField] protected bool addCorners = false;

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



        [NonSerialized] public int RevealerArrayPosition;//观察者索引，在Active数组中
        [NonSerialized] public int RevealerGPUDataPosition;//缓冲区数据索引

        [NonSerialized] public bool CurrentlyStaticRevealer = false;

        protected FogOfWarWorld.RevealerInfoStruct RevealerInfoStruct;//视野信息
        protected FogOfWarWorld.RevealerDataStruct RevealerDataStruct;//状态信息
        protected bool IsRegistered = false;//是否已注册

        [NonSerialized] public int NumberOfPoints;//视野段数
        [NonSerialized] public float2[] OutputDirections;
        [NonSerialized] public float[] OutputDistances;
        

        protected Transform CachedTransform;

        protected float3 EyePosition;
        protected float2 RevealerPosition = new float2();
        protected float RevealerHeightPosition;

        #region Unity生命周期

        private void OnEnable()
        {
            RegisterRevealer();
        }

        private void OnDisable()
        {
            DeregisterRevealer();
        }

        private void OnDestroy()
        {
            
        }

        #endregion

        public void RevealHiders()
        {
            //TODO:完成判断空间加速，选Hash方法或Legacy方法，暂时不用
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
            if(FogOfWarWorld.instance == null)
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
            //TODO:HiderSeeker实例化

            int maxPossibleSegment = FogOfWarWorld.instance.MaxPossibleSegmentPerRevaler;

            //TODO:实例化段方向/距离

            //TODO:实例化空间加速桶

            IsRegistered = true;
            RevealerGPUDataPosition = FogOfWarWorld.instance.RegisterRevealer(this);
            RevealerInfoStruct = new FogOfWarWorld.RevealerInfoStruct();
            RevealerDataStruct = new FogOfWarWorld.RevealerDataStruct();

            //SetupOnRegister();//细化边缘，暂时不用

            RevealerValuesChanged();

            ManualCalculateLineOfSight();
        }

        public void DeregisterRevealer()
        {

        }

        #region 用户函数
        public void SetRevealerAsStatic(bool IsStatic)
        {

        }

        public void ManualCalculateLineOfSight()
        {
            LineOfSightPhase1();
            LineOfSightPhase2();
        }

        #endregion

        protected bool CircleIsComplete;
        [NonSerialized] public float TotalRevealerRadius;
        protected float currentInnerSoftenAmount;

        protected float hiderSightDist;
        protected float hiderSightDistSq;
        protected float unobscuredHiderSightDist;
        protected float unobscuredHiderSightDistSq;
        protected float hiderHeightSightDist;
        protected float halfViewAngle;
        protected float cosHalfViewAngle;

        public virtual void SetCachedRayDistance()
        {
            TotalRevealerRadius = viewRadius;
            currentInnerSoftenAmount = 0;
            //TODO:判断软化，加软化距离

            RevealerDataStruct.RevealerTotalVisionRadius = TotalRevealerRadius;

            //TODO:计算Hider看见距离
            //TODO:启用软化的距离

            if (useOcclusion)
            {
                //TODO:启用遮挡的无遮挡事视野距离
            }
            else
            {
                unobscuredHiderSightDist = hiderSightDist;
            }

            unobscuredHiderSightDistSq = unobscuredHiderSightDist * unobscuredHiderSightDist;

            hiderSightDist = math.max(hiderSightDist, unobscuredHiderSightDist);
            hiderSightDistSq = hiderSightDist * hiderSightDist;

            hiderHeightSightDist = visionHeight;
            //TODO:判断是否使用软化，否则加上高度软化

        }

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
        protected abstract void SetCachedForward();
        protected abstract float GetEyeRotation();

        [NonSerialized] public float3 ForwardVectorCached;
        protected float2 ForwardVectorProjectedCached;
        public virtual void LineOfSightPhase1()
        {
            //TODO:设定视野位置;设置位置，高度;numberofpoints = 0
            EyePosition = GetEyePosition();
            SetPositionAndHeight();

            NumberOfPoints = 0;
        }

        public virtual void LineOfSightPhase2()
        {
            //?什么都没做
        }
    }
}
