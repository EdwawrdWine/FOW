using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using Unity.VisualScripting;
using UnityEngine;

namespace FOW
{
    public class FogOfWarWorld : MonoBehaviour
    {
        #region 可序列化参数
        //RENDERING OPTIONS
        //渲染选项====================================================================
        public FogOfWarType FogType = FogOfWarType.Hard;
        public FogOfFadeType FogFade = FogOfFadeType.zhanwei;

        public float SightExtraAmount = .01f;//视野额外扩展，防z冲突
        [Tooltip("控制额外软化视野距离")]
        public float EdgeSoftenDistance = .1f;
        public float MaxFogDistance = 10000f;//最大迷雾渲染距离

        //SHADER OPTIONS
        //Shader选项==================================================================
        [SerializeField] private FogOfWarAppearance FogAppearance;

        [Tooltip("迷雾颜色")]
        public Color UnknownColor = new Color(.35f, .35f, .35f);

        //纯色不需要额外选项
        #region Grayscale采样选项
        public float SaturationStrength = 0;
        #endregion

        #region BlurFog着色选项

        #endregion

        #region Texture采样着色选项

        #endregion

        #region Outline着色选项

        #endregion

        //EXTRA RENDERING OPTIONS
        //额外渲染选项=================================================================
        #region 像素化
        public bool PixelateFog = false;
        public bool WorldSpacePixelate = false;

        public bool RoundRevalerPosition = false;
        public Vector2 PixelGridOffset;
        #endregion
        //SAMPLING MODE OPTIONS
        //采样模式选项=================================================================
        public FogSampleMode FOWSamplingMode = FogSampleMode.Pixel_Perfect;

        //FOW TEXTURE OPTIONS
        //FOW纹理选项=================================================================

        //WORLD BOUNDS
        //世界边界=====================================================================

        //CONFIG AND OPTIMIZATION
        //配置和优化====================================================================
        public FowUpdateMethod UpdateMethod = FowUpdateMethod.LateUpdate;//更新策略
        public RevealerUpdateMethod RevealerUpdateMode = RevealerUpdateMethod.Every_Frame;

        //utility options
        //工具选项=======================================================================
        public int MaxPossibleRevealers = 256;//最大观察者数
        public int MaxPossibleSegmentPerRevaler = 128;//单观察者最大段数

        public bool is2D = false;//默认无
        public GamePlane GamePlaneOrientation = GamePlane.XZ;//3D

        #endregion

        #region 运行时数据
        public static FogOfWarWorld instance;//单例

        public static bool UsingSoftening;

        public Material FogOfWarMaterial;

        static int TotalMaximumSightSegment;

        public static ComputeBuffer ActiveRevealerIndicesBuffer;//活跃观察者索引，非空间哈希使用
        public static ComputeBuffer RevealerInfoBuffer;
        public static ComputeBuffer RevealerDataBuffer;
        public static ComputeBuffer AnglesBuffer;//视野段

        #region 观察者数据

        public static FogOfWarRevealer[] ActiveRevealers;//活跃(正在移动或其他)数组(渲染顺序)
        public static FogOfWarRevealer[] UnsortedRevealers;//未排序数组(注册顺序)
        public static int NumActiveRevealers;//活跃数
        public static int numDynamicRevealers;
        public static List<int> DeregisteredRevealerIDs = new List<int>();
        private static int numDeregisteredRevealers = 0;
        public static List<FogOfWarRevealer> RevealersToRegister = new List<FogOfWarRevealer>();
        #endregion

        #region 隐藏者数据

        #endregion

        private static int[] indiciesDataToSet = new int[1];//临时索引数组
        public static bool UsingFowTexture;//是否启用迷雾纹理

        private static bool revealerSeesHiders;//观察者是否看到Hider

        #endregion

        #region Shader属性专属ID

        //compute buffer shader ids
        int activeRevealerIndicesID = Shader.PropertyToID("_ActiveRevealerIndices");
        int revealerInfoID = Shader.PropertyToID("_RevealerInfoBuffer");
        int revealerDataID = Shader.PropertyToID("_RevealerDataBuffer");
        int sightSegmentBufferID = Shader.PropertyToID("_SightSegmentBuffer");

        static int FowEffectStrengthID = Shader.PropertyToID("FowEffectStrength");
        int numRevealersID = Shader.PropertyToID("_NumRevealers");
        int materialColorID = Shader.PropertyToID("_unKnownColor");
        int extraRadiusID = Shader.PropertyToID("_extraRadius");
        int maxDistanceID = Shader.PropertyToID("_maxDistance");
        //int fadePowerID = Shader.PropertyToID("_fadePower");
        //int saturationStrengthID = Shader.PropertyToID("_saturationStrength");
        //int blurStrengthID = Shader.PropertyToID("_blurStrength");
        //int blurPixelOffsetMinID = Shader.PropertyToID("_blurPixelOffsetMin");
        //int blurPixelOffsetMaxID = Shader.PropertyToID("_blurPixelOffsetMax");
        //int blurSamplesID = Shader.PropertyToID("_blurSamples");
        //int blurPeriodID = Shader.PropertyToID("_samplePeriod");
        //int fowTetureID = Shader.PropertyToID("_fowTexture");
        //int fowTilingID = Shader.PropertyToID("_fowTiling");
        //int fowSpeedID = Shader.PropertyToID("_fowScrollSpeed");
        #endregion

        #region 数据结构(与Shader通信核心)

        [StructLayout(LayoutKind.Sequential)]//强制特性严格按代码字段声明顺序排列，因为要传到ComputerBuffer要严格按代码顺序读内存
        public struct RevealerInfoStruct
        {
            public int StartIndex;//在段缓冲区中起始索引

            public float RevealerVisionRadius;//观察者视野半径
            public float RevealerVisionRadiusFade;//视野半径软化

            public float innerSoftenThreshold;//内部软化阈值
            public float invInnerSoftenThreshold;//内部软化阈值倒数(干嘛?)

            public float UnobscuredRadius;//不受遮挡半径
            public float UnobscuredSoftenRadius;//不受遮挡软化半径

            public float VisionHeight;//视野高度
            public float VisionHeightFade;//视野高度软化，垂直方向加渐变
            public float Opacity;//不透明度
            public int UseOcclusion;   //是否使用遮挡(估计是看穿障碍物检测到Hider?)，0 false, 1 true
        };

        [StructLayout(LayoutKind.Sequential)]
        public struct RevealerDataStruct
        {
            public float RevealerTotalVisionRadius;//加上软化的总视野半径
            public Vector2 RevealerPosition;//观察者位置
            public float RevealerHeight;//观察者高度
            public int NumSegments;//段数
        };

        [StructLayout(LayoutKind.Sequential)]
        public struct GpuSightSegment
        {
            public float2 direction;//归一化段方向向量
            public float length;//长度
        };


        public enum FogOfWarType
        {
            Hard,
            Soft
        };
        public enum FogOfFadeType
        {
            zhanwei
        };

        public enum FogOfWarAppearance
        {
            Solid_Color,
            GrayScale,
            Blur,
            Texture_Sample,
            Outline,
            None
        };

        public enum FogSampleMode
        {
            Pixel_Perfect,
            Texture,
            Both
        };

        public enum FowUpdateMethod
        {
            Update,
            LateUpdate,
            StartInUpdateFinishInLateUpdate
        };

        public enum RevealerUpdateMethod
        {
            Every_Frame,
            N_Per_Frame,
            Controlled_ElseWhere
        };

        public enum GamePlane
        {
            XZ,
            XY,
            YZ
        };
        #endregion

        #region Unity生命周期
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void OnLoad()
        {
            ResetStatics();
        }

        static void ResetStatics()
        {
            //TODO:重置静态变量
        }

        private void Awake()
        {
            Initialize();
        }

        private void OnEnable()
        {
            Initialize();
        }

        private void OnDisable()
        {
            Cleanup();
        }

        private void OnDestroy()
        {
            Cleanup();
        }

        private void Update()
        {
            if (UpdateMethod == FowUpdateMethod.Update)
            {
                CalculateFOWPhaseOne();
                CalculateFOWPhaseTwo();
            }
            else if (UpdateMethod == FowUpdateMethod.StartInUpdateFinishInLateUpdate)
                CalculateFOWPhaseOne();
        }

        private void LateUpdate()
        {
            if (UpdateMethod == FowUpdateMethod.LateUpdate)
            {
                CalculateFOWPhaseOne();
                CalculateFOWPhaseTwo();
            }
            else if (UpdateMethod == FowUpdateMethod.StartInUpdateFinishInLateUpdate)
                CalculateFOWPhaseTwo();
        }

        #endregion

        #region 迷雾/观察者更新
        void CalculateFOWPhaseOne()
        {
            if (NumActiveRevealers <= 0)
            {
                return;
            }
            #region 空间加速判断
            //TODO:空间加速
            #endregion
            switch (RevealerUpdateMode)
            {
                case RevealerUpdateMethod.Every_Frame:
                    for (int i = 0; i < NumActiveRevealers; i++)
                    {
                        var revealer = ActiveRevealers[i];
                        //判断是否当前静止
                        if (!revealer.CurrentlyStaticRevealer)
                        {
                            revealer.LineOfSightPhase1();
                        }
                        //暂时不用
                        //if (revealerSeesHiders)
                        //{
                        //    revealer.RevealHiders();
                        //}
                    }
                    break;
                case RevealerUpdateMethod.N_Per_Frame:
                    //TODO
                    break;
                case RevealerUpdateMethod.Controlled_ElseWhere: break;
            }

        }
        void CalculateFOWPhaseTwo()
        {
            if (NumActiveRevealers > 0)
            {
                switch (RevealerUpdateMode)
                {
                    case RevealerUpdateMethod.Every_Frame:
                        for (int i = 0; i < NumActiveRevealers; i++)
                        {
                            if (!ActiveRevealers[i].CurrentlyStaticRevealer)
                            {
                                ActiveRevealers[i].LineOfSightPhase2();
                            }
                        }
                        break;
                    case RevealerUpdateMethod.N_Per_Frame:
                        //TODO
                        break;
                    case RevealerUpdateMethod.Controlled_ElseWhere: break;
                }
            }
            RenderFogTexture();
        }
        //TODO：
        public void RenderFogTexture()
        {
            if (!UsingFowTexture)
            {
                return;
            }
        }
        #endregion

        #region 初始化/清理
        public void Initialize()
        {
            if (instance != null)
            {
                return;
            }
            instance = this;

            SetFowEffectStrength(1);//这里要设该死的迷雾强度，不然默认为0透明

            if (!is2D)
            {
                FogOfWarRevealer3D.Projection = new FogOfWarRevealer3D.PlaneProjection(GamePlaneOrientation);
            }
            else
            {
                FogOfWarRevealer3D.Projection = new FogOfWarRevealer3D.PlaneProjection(GamePlane.XY);
            }

            TotalMaximumSightSegment = MaxPossibleRevealers * MaxPossibleSegmentPerRevaler;

            ActiveRevealers = new FogOfWarRevealer[MaxPossibleRevealers];//定义最大活动观察者数组
            UnsortedRevealers = new FogOfWarRevealer[MaxPossibleRevealers];
            //TODO:Hider

            ActiveRevealerIndicesBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(int)), ComputeBufferType.Default);
            RevealerInfoBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(RevealerInfoStruct)), ComputeBufferType.Default);
            RevealerDataBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(RevealerDataStruct)), ComputeBufferType.Default);

            SightSegmentsUploadData = new GpuSightSegment[MaxPossibleSegmentPerRevaler];//构造单个观察者的视野段数组
            AnglesBuffer = new ComputeBuffer(TotalMaximumSightSegment, Marshal.SizeOf(typeof(GpuSightSegment)), ComputeBufferType.Default);//为所有段分配缓冲区

            //TODO:初始化迷雾纹理相关

            if (FogOfWarMaterial != null)
            {
                Destroy(FogOfWarMaterial);
            }
            SetFogShader();
            //TODO:判断是否空间加速
            //TODO:判断是否用HidersUseFogTexture
            UpdateAllMaterialProperties();
            //TODO:更新FowBounds

            foreach (FogOfWarRevealer revealer in RevealersToRegister)
            {
                if (revealer != null)
                {
                    revealer.RegisterRevealer();
                }
            }
            RevealersToRegister.Clear();

            //foreach ()
            //{
            //TODO:注册Hider
            //}

        }
        void Cleanup()
        {
            if(FogOfWarMaterial != null)
            {
                Destroy(FogOfWarMaterial);
            }
            //if(FogOfWarMaterial != null)
            //{
            //    Destroy(FowTextureMaterial);
            //}暂时不用，因为不保存纹理

            //注销观察者
            for(int i = NumActiveRevealers - 1;i >= 0; i--)
            {
                FogOfWarRevealer revealer = ActiveRevealers[i];
                revealer.DeregisterRevealer();
                RevealersToRegister.Add(revealer);
            }

            //TODO:注销Hider

            //释放缓冲区
            if(RevealerDataBuffer != null)
            {
                ActiveRevealerIndicesBuffer.Dispose();
                RevealerInfoBuffer.Dispose();
                RevealerDataBuffer.Dispose();
                AnglesBuffer.Dispose();
            }

            //TODO:释放迷雾纹理,暂时不用，因为不保存纹理

            //TODO:释放异步读取器，暂时不用

            //TODO:清理空间哈希，暂时不用
        }

        public static float3 UpVector;
        public static float3 ForwardVector;

        //设置迷雾Shader
        public void SetFogShader()
        {

            UsingSoftening = false;
            string shaderName = "Hidden/FullScreen/FOW";
            switch (FogAppearance)
            {
                case FogOfWarAppearance.Solid_Color: shaderName += "/SolidColor"; break;
                case FogOfWarAppearance.GrayScale: shaderName += "/GrayScale"; break;
                case FogOfWarAppearance.Blur: shaderName += "/Blur"; break;
                case FogOfWarAppearance.Texture_Sample: shaderName += "/TextureSample"; break;
                case FogOfWarAppearance.Outline: shaderName += "/Outline"; break;
                case FogOfWarAppearance.None: shaderName += "Hidden/BlitCopy"; break;
            }
            FogOfWarMaterial = new Material(Shader.Find(shaderName));

            InitializeFogProperties(FogOfWarMaterial);
            UpdateMaterialProperties(FogOfWarMaterial);
        }
        //初始化迷雾材质属性
        public void InitializeFogProperties(Material material)
        {
            material.DisableKeyword("IS_2D");
            material.SetInt("_fowPlane", 1);//测试
            if (!is2D)
            {
                switch (GamePlaneOrientation)
                {
                    case GamePlane.XZ:
                        material.SetInt("_fowPlane", 1);
                        UpVector = Vector3.up;
                        break;
                    case GamePlane.XY:
                        material.SetInt("_fowPlane", 2);
                        UpVector = -Vector3.forward;
                        break;
                    case GamePlane.YZ:
                        material.SetInt("_fowPlane", 3);
                        UpVector = Vector3.right;
                        break;
                }
            }
            else
            {
                //TODO:2D
            }

            BindComputerBuffersToMaterial(material);
            //TODO:绑定空间哈希缓冲区到材质
        }
        // 绑定ComputeBuffer到材质
        public void BindComputerBuffersToMaterial(Material material)
        {
            material.SetBuffer(activeRevealerIndicesID, ActiveRevealerIndicesBuffer);
            material.SetBuffer(revealerInfoID, RevealerInfoBuffer);
            material.SetBuffer(revealerDataID, RevealerDataBuffer);
            material.SetBuffer(sightSegmentBufferID, AnglesBuffer);
        }

        public void UpdateMaterialProperties(Material material)
        {
            material.DisableKeyword("HARD");
            material.DisableKeyword("SOFT");
            bool newUsingSoftening = false;
            switch (FogType)
            {
                case FogOfWarType.Hard: material.EnableKeyword("HARD"); break;
                case FogOfWarType.Soft: material.EnableKeyword("SOFT"); newUsingSoftening = true; break;
            }

            if (UsingSoftening != newUsingSoftening)
            {
                UsingSoftening = newUsingSoftening;
                for (int i = 0; i < NumActiveRevealers; i++)
                {
                    ActiveRevealers[i].SetCachedRayDistance();
                }
            }

            material.SetInt("BLEED", 0);
            //if (AllowBleeding)边缘渗透暂时不用
            //{
            //    material.SetInt("BLEED", 1);
            //}

            material.SetColor(materialColorID, UnknownColor);
            material.SetFloat(extraRadiusID, SightExtraAmount);

            material.SetFloat(Shader.PropertyToID("_edgeSoftenDistance"), EdgeSoftenDistance);
            material.SetFloat(maxDistanceID, MaxFogDistance);

            #region 像素化
            material.DisableKeyword("PIXELATE");
            //TODO
            material.SetInt("_pixelateWS", 0);
            //TODO

            #endregion

            //material.SetFloat("_pixelDensity", PixelDensity);
            //TODO:迷雾效果

            material.SetInt("_invertEffect", 0);
            //TODO:迷雾渐变
            //switch (FogFade)
            //{

            //}

            //TODO:迷雾混合模式判断

            switch (FogAppearance)
            {
                case FogOfWarAppearance.Solid_Color:
                    break;
                case FogOfWarAppearance.GrayScale:
                    //TODO:material.SetFloat(saturationStrengthID,SaturationStrength);
                    break;
                case FogOfWarAppearance.Blur:
                    //TODO:
                    break;
                case FogOfWarAppearance.Texture_Sample:
                    //TODO:
                    break;
                case FogOfWarAppearance.Outline:
                    //TODO:
                    break;
            }

            material.DisableKeyword("SAMPLE_REALTIME");
            if (FOWSamplingMode == FogSampleMode.Pixel_Perfect || FOWSamplingMode == FogSampleMode.Both)
            {
                material.EnableKeyword("SAMPLE_REALTIME");
            }
            material.DisableKeyword("SAMPLE_TEXTURE");
            material.DisableKeyword("USE_TEXTURE_BLUR");
            //TODO:采样模式，暂时不用

            //TODO:判断material是否等于FowTextureMaterial，暂时不用

            material.DisableKeyword("USE_WORLD_BOUNDS");
            //TODO:判断是否再生，暂时不用

            material.SetFloat("_worldBoundsInfluence", 0);
            //TODO:判断是否启用世界边界，暂时不用

            //设置材质边界，暂时不用SetMaterialBounds(material);


            //material.SetInt("_fowPlane", 1);
            //material.SetFloat("FowEffectStrength", 1.0f);
        }
        public void UpdateAllMaterialProperties()
        {
            //现在直接设不用Fowtexture
            UsingFowTexture = false;

            UpdateMaterialProperties(FogOfWarMaterial);
            //if(FowTextureMaterial != null)
            //{

            //}
            //foreach()这里更新Hider暂时不用

        }


        #endregion

        #region 观察者跟踪

        void SetNumRevealers()
        {
            if(FogOfWarMaterial != null)
            {
                SetNumRevealers(FogOfWarMaterial);
            }
            //TODO:设贴图材质
            //TODO:每个隐藏者
        }
        public void SetNumRevealers(Material material)
        {
            material.SetInt(numRevealersID, NumActiveRevealers);
        }
        public int RegisterRevealer(FogOfWarRevealer newRevealer)
        {
            int emptySlotID = NumActiveRevealers;//活跃数作为新RevealerID，thisID
            
            NumActiveRevealers++;
            if (!newRevealer.CurrentlyStaticRevealer)
            {
                numDynamicRevealers++;
            }
            SetNumRevealers();

            ActiveRevealers[emptySlotID] = newRevealer;
            newRevealer.RevealerArrayPosition = emptySlotID;//这里是直接知道了在这个位置

            int newID = emptySlotID;
            if(numDeregisteredRevealers > 0)
            {
                newID = DeregisteredRevealerIDs[0];
                DeregisteredRevealerIDs.RemoveAt(0);
                numDeregisteredRevealers--;
            }
            indiciesDataToSet[0] = newID;
            ActiveRevealerIndicesBuffer.SetData(indiciesDataToSet, 0, emptySlotID, 1);

            UnsortedRevealers[newID] = newRevealer;

            return newID;
        }
        #endregion

        #region Shader数据上传

        //把Info传到InfoBuffer
        private RevealerInfoStruct[] _revealerInfoToSet = new RevealerInfoStruct[1];//临时数组
        public void UpdateRevealerInfo(int id,RevealerInfoStruct info)
        {
            _revealerInfoToSet[0] = info;
            RevealerInfoBuffer.SetData(_revealerInfoToSet, 0, id, 1);
        }
        private GpuSightSegment[] SightSegmentsUploadData;
        private RevealerDataStruct[] _revealerDataToSet = new RevealerDataStruct[1];//临时Data数组
        public void UpdateRevealerData(int gpuPositionId,in RevealerDataStruct data,int numHits, float2[] directions, float[] distances)
        {
            UpdateRevealerDataLegacy(gpuPositionId,data,numHits,directions,distances);
        }
        void UpdateRevealerDataLegacy(int gpuPositionId, in RevealerDataStruct data, int numHits, float2[] directions, float[] distances)
        {
            _revealerDataToSet[0] = data;
            RevealerDataBuffer.SetData(_revealerDataToSet, 0, gpuPositionId, 1);

            if(numHits == 0)
            {
                return;
            }else if(numHits > MaxPossibleSegmentPerRevaler)
            {
                Debug.LogError($"尝试注册第{numHits}段，大于最大段数{MaxPossibleSegmentPerRevaler}");
                return;
            }
            //此下为分配段缓冲区
            for(int i = 0; i < numHits; i++)
            {
                ref var segment = ref SightSegmentsUploadData[i];
                segment.direction = directions[i];
                segment.length = distances[i];
            }

            AnglesBuffer.SetData(SightSegmentsUploadData,0,gpuPositionId * MaxPossibleSegmentPerRevaler,numHits);
        }


        public static void OnPreRenderFog()
        {
            //判断是否空间加速且使用像素精确
        }

        public static void SetFowEffectStrength(float strength)
        {
            Shader.SetGlobalFloat(FowEffectStrengthID, strength);
        }

        public FogOfWarAppearance GetFowAppearance()
        {
            return FogAppearance;
        }
        #endregion
    }
}
