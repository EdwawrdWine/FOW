using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using JetBrains.Annotations;
using Unity.Collections;
using Unity.Mathematics;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace FOW
{
    [DefaultExecutionOrder(-100)]
    public class FogOfWarWorld : MonoBehaviour
    {
        #region 可序列化参数
        //RENDERING OPTIONS
        //渲染选项====================================================================
        public FogOfWarType FogType = FogOfWarType.Hard;
        public FogOfFadeType FogFade = FogOfFadeType.zhanwei;//TODO//迷雾渐变方式
        public float FogFadePower = 1;
        //TODO：FogFade淡入淡出渐变指数；BlendType混合模式
        public FogOfWarBlendMode BlendType = FogOfWarBlendMode.Additive;//混合模式，和视野有关两个视野叠在一起是变亮还是选最大

        #region 抖动选项
        [Tooltip("使用抖动而非真实透明度")]
        public bool UseDithering = false;//抖动代替透明度
        public float DitherSize = 20;//抖动大小
        #endregion

        [Tooltip("防止产生Z冲突")]
        public float SightExtraAmount = .01f;//视野额外扩展，防z冲突
        [Tooltip("控制额外软化视野距离")]
        public float EdgeSoftenDistance = .1f;
        [Tooltip("控制FOW最大渲染距离")]
        public float MaxFogDistance = 1000f;//最大迷雾渲染距离

        //SHADER OPTIONS
        //Shader选项==================================================================
        [SerializeField] private FogOfWarAppearance FogAppearance;//迷雾类型

        [Tooltip("迷雾颜色")]
        public Color UnknownColor = new Color(.35f, .35f, .35f);//迷雾颜色

        //纯色不需要额外选项
        #region Grayscale采样选项
        [Tooltip("灰度饱和度")]
        public float SaturationStrength = 0;//饱和度，1原色，0灰色
        #endregion

        #region BlurFog着色选项
        [Tooltip("模糊强度")]
        public float BlurStrength = 1;
        [Range(0, 2)]
        public float BlurDistanceScreenPercentMin = .1f;
        [Range(0, 2)]
        public float BlurDistanceScreenPercentMax = 1;
        [Tooltip("模糊采样次数")]
        public int BlurSamples = 6;//采样模糊次数
        #endregion

        #region Texture采样着色选项
        public Texture2D FogTexture;//迷雾纹理，外面拖进来的
        public bool UseTriplanar = true;//三平面映射
        public Vector2 FogTextureTiling = Vector2.one;//纹理平铺，越图案越密
        public Vector2 FogScrollSpeed = Vector2.one;//纹理滚动速度
        #endregion

        #region Outline着色选项
        public float OutlineThickness = .1f;//边缘厚度
        #endregion

        //EXTRA RENDERING OPTIONS
        //额外渲染选项=================================================================
        #region 像素化
        public bool PixelateFog = false;
        public bool WorldSpacePixelate = false;

        public bool RoundRevalerPosition = false;
        public Vector2 PixelGridOffset;
        #endregion
        //TODO
        #region 世界边界
        public bool UseWorldBounds;
        public float WorldBoundsSoftenDistance = 1f;//边界软化距离
        public float WorldBoundsInfluence = 1;//影响度
        #endregion

        public bool InvertFowEffect;//反转迷雾效果？
        [Tooltip("允许迷雾以弧形轻微渗透障碍物边缘")]
        public bool AllowBleeding = false;//迷雾弧形轻微渗透障碍物边缘

        //SAMPLING MODE OPTIONS
        //采样模式选项=================================================================
        public FogSampleMode FOWSamplingMode = FogSampleMode.Pixel_Perfect;//迷雾采样模式：像素精确，纹理，两者

        #region TextureSample纹理采样迷雾选项
        /// <summary>
        /// 大概是，普通模式通过Revealer射线检测Hider；
        /// 纹理采样模式则保存一张RenderTexture(FOW_RT)，存储迷雾状态，
        /// 通过异步回读Async，从GPU读取纹理到CPU。
        /// 类AsyncFogTextureReader中的方法CanSeeHider，
        /// 采样Hiders若纹理亮度小于阈值则判定Hider可见
        /// </summary>
        [Tooltip("当true时，Hiders将用存储的纹理迷雾采样，而非Revealers的视野")]
        public bool HidersUseFogTexture = true;
        [Tooltip("在迷雾纹理中Hider可见的阈值")]
        [Range(0,1f)]
        public float HiderSeenThreshold = .5f;
        [Tooltip("When true, sampling the fog texture on the CPU will be much faster, but will calculate it even when its not needed." +
            "\n\nYou should definitely keep this true if you need to sample the fog texture from code frequently." +
            "\n\nIf Hiders Use Fog Texture is true, then this is also true.")]
        public bool AsyncReadbackFogDataToCpu = false;

        [Tooltip("恒定模糊，对纹理模糊处理，清晰边缘检测不用")]
        public bool UseConstantBlur = true;//恒定模糊
        public int ConstantTextureBlurQuality = 2;//纹理模糊质量
        public float ConstantTextureBlurAmount = 0.75f;//纹理模糊量
                                                       //public bool
        #endregion


        //FOW TEXTURE OPTIONS
        //FOW纹理选项=================================================================
        public bool UseMiniMap;

        public int FowResX = 512;//纹理宽度
        public int FowResY = 512;//纹理高度

        //TODO迷雾重生选项
        #region 迷雾重生
        public bool UseRegrow;

        public float InitialFogExplorationValue = 0;
        #endregion

        //WORLD BOUNDS
        //世界边界=====================================================================
        public Bounds WorldBounds = new Bounds(Vector3.zero, Vector3.one);//包围盒类型，原点，边长

        //CONFIG AND OPTIMIZATION
        //配置和优化====================================================================
        public FowUpdateMethod UpdateMethod = FowUpdateMethod.LateUpdate;//更新策略
        public RevealerUpdateMethod RevealerUpdateMode = RevealerUpdateMethod.Every_Frame;//Revealer更新策略
        [Tooltip("每帧最大Revealer更新数")]
        public int MaxNumRevealersPerFrame = 25;

        //TODO空间哈希配置

        //utility options
        //工具选项=======================================================================
        [Tooltip("最大Revealer数")]
        public int MaxPossibleRevealers = 256;//最大Revealer数
        [Tooltip("最大单个Revealer的视野段数")]
        public int MaxPossibleSegmentPerRevaler = 128;//单Revealer最大段数
        [Tooltip("最大Hider数")]
        public int MaxPossibleHiders = 512;

        public bool is2D = false;//默认无
        [FormerlySerializedAs("gamePlane")]
        public GamePlane GamePlaneOrientation = GamePlane.XZ;//3D

        #endregion

        #region 运行时数据
        public static FogOfWarWorld instance;//单例

        public static bool UsingSoftening;

        public Material FogOfWarMaterial;//迷雾材质和Shader绑定了，用这个改Shader上的属性
        //TextureFog相关
        public Material FowTextureMaterial;//最终使用纹理材质
        static RenderTexture FOW_RT;//当前纹理
        static RenderTexture FOW_TEMP_RT;//新纹理

        static int TotalMaximumSightSegment;//最大总段数 = 最大Revealer数 * 最大单个Revealer段数
        //GPU缓冲区
        public static ComputeBuffer ActiveRevealerIndicesBuffer;//索引映射Buffer，逻辑(Revealer)索引->物理(Buffer)索引
        public static ComputeBuffer RevealerInfoBuffer;//静态，视野InfoBuffer
        public static ComputeBuffer RevealerDataBuffer;//动态，状态DataBuffer
        public static ComputeBuffer AnglesBuffer;//视野段Buffer

        #region 观察者数据

        public static FogOfWarRevealer[] ActiveRevealers;//活跃Revealers数组
        public static FogOfWarRevealer[] UnsortedRevealers;//未排序数组，Revealer数据在Buffer中存储顺序数组
        public static int NumActiveRevealers;//活跃Revealer数
        public static int numDynamicRevealers;//动态Revealer数
        public static List<int> DeregisteredRevealerIDs = new List<int>();//记录已注销的RevealerID，记录ActiveRevealers数组的空缺
        private static int numDeregisteredRevealers = 0;//记录已注销的Revealer数量，RegisterR用来判断是否要填空
        public static List<FogOfWarRevealer> RevealersToRegister = new List<FogOfWarRevealer>();//等待注册。处理Revealer比FOWW先准备好的情况，若instance==null则将自身加入此List等待FOWW来注册
        #endregion

        #region 隐藏者数据

        public static FogOfWarHider[] ActiveHiders;//活跃Hider
        public static FogOfWarHider[] UnsortedHiders;//未排序，记录index存的是谁的数组
        public static int[] ActiveHiderIndices;//活跃索引
        public static int NumActiveHiders;
        public static List<PartialHider> PartialHiders = new List<PartialHider>();
        public static List<int>DeregisteredHiderIDs = new List<int>();
        private static int numDeregisteredHiders = 0;
        public static List<FogOfWarHider>HidersToRegister = new List<FogOfWarHider>();
        
        #endregion

        private static int[] indiciesDataToSet = new int[1];//临时Buffer索引数组
        public static bool UsingFowTexture;//是否启用迷雾纹理

        //异步纹理读取器
        private AsyncFogTextureReader _asyncFogTextureReader;
        private static bool revealerSeesHiders;//观察者是否看到Hider

        #endregion

        #region Shader属性专属ID

        //compute buffer shader ids
        int activeRevealerIndicesID = Shader.PropertyToID("_ActiveRevealerIndices");//索引映射表，逻辑(Revealer)索引->物理(Buffer)索引
        int revealerInfoID = Shader.PropertyToID("_RevealerInfoBuffer");//静态，视野相关属InfoBuffer
        int revealerDataID = Shader.PropertyToID("_RevealerDataBuffer");//动态，状态相关DataBuffer
        int sightSegmentBufferID = Shader.PropertyToID("_SightSegmentBuffer");//视野段Buffer(方向，长度)

        static int FowEffectStrengthID = Shader.PropertyToID("FowEffectStrength");//迷雾强度
        int numRevealersID = Shader.PropertyToID("_NumRevealers");//Revealer数
        int materialColorID = Shader.PropertyToID("_unKnownColor");//材质颜色
        int extraRadiusID = Shader.PropertyToID("_extraRadius");//额外视野
        int maxDistanceID = Shader.PropertyToID("_maxDistance");//最大渲染距离
        //int fadePowerID = Shader.PropertyToID("_fadePower");//TODO:淡入淡出强度？
        //Gray迷雾相关
        int saturationStrengthID = Shader.PropertyToID("_saturationStrength");//灰度饱和度
        //Blur迷雾相关
        int blurStrengthID = Shader.PropertyToID("_blurStrength");
        int blurPixelOffsetMinID = Shader.PropertyToID("_blurPixelOffsetMin");
        int blurPixelOffsetMaxID = Shader.PropertyToID("_blurPixelOffsetMax");
        int blurSamplesID = Shader.PropertyToID("_blurSamples");
        int blurPeriodID = Shader.PropertyToID("_samplePeriod");
        //Texture迷雾相关
        int fowTetureID = Shader.PropertyToID("_fowTexture");
        int fowTilingID = Shader.PropertyToID("_fowTiling");
        int fowSpeedID = Shader.PropertyToID("_fowScrollSpeed");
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
            Linear,
            Exponential,
            Smooth,
            Smoother,
            Smoothstep,
            zhanwei
        };

        public enum FogOfWarBlendMode
        {
            Max,//取每颜色通道最大值rgb
            Additive,//加法rgb相加
        }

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
        //重置所有静态变量，防止场景切换数据残留
        static void ResetStatics()
        {
            //重置静态变量
            instance = null;
            PartialHiders = new List<PartialHider>();

            NumActiveRevealers = 0;
            numDynamicRevealers = 0;
            RevealersToRegister = new List<FogOfWarRevealer>();
            DeregisteredRevealerIDs = new List<int>();
            numDeregisteredRevealers = 0;

            NumActiveHiders = 0;
            HidersToRegister = new List<FogOfWarHider>();
            DeregisteredHiderIDs = new List<int>();
            numDeregisteredHiders = 0;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void OnLoad()
        {
            ResetStatics();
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

        int currentIndex = 0;//记录上一帧更新到了哪个Revealer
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
            //Hider
            ActiveHiders = new FogOfWarHider[MaxPossibleRevealers];
            UnsortedHiders = new FogOfWarHider[MaxPossibleHiders];

            //初始化Buffer
            ActiveRevealerIndicesBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(int)), ComputeBufferType.Default);
            RevealerInfoBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(RevealerInfoStruct)), ComputeBufferType.Default);
            RevealerDataBuffer = new ComputeBuffer(MaxPossibleRevealers, Marshal.SizeOf(typeof(RevealerDataStruct)), ComputeBufferType.Default);

            SightSegmentsUploadData = new GpuSightSegment[MaxPossibleSegmentPerRevaler];//构造单个观察者的视野段数组
            AnglesBuffer = new ComputeBuffer(TotalMaximumSightSegment, Marshal.SizeOf(typeof(GpuSightSegment)), ComputeBufferType.Default);//为所有段分配缓冲区

            //初始化迷雾纹理相关
            if (UseMiniMap || FOWSamplingMode == FogSampleMode.Texture || FOWSamplingMode == FogSampleMode.Both)
            {
                if (FowTextureMaterial != null)
                    Destroy(FowTextureMaterial);
                FowTextureMaterial = new Material(Shader.Find("Hidden/FullScreen/FOW/FOW_RT"));
                InitFOWRT();//初始化迷雾渲染纹理

                BindComputeBuffersToMaterial(FowTextureMaterial);
                UpdateMaterialProperties(FowTextureMaterial);
                FowTextureMaterial.EnableKeyword("IGNORE_HEIGHT");
            }

            if (FogOfWarMaterial != null)
            {
                Destroy(FogOfWarMaterial);
            }
            SetFogShader();
            EnableKeywordOnAllMaterials("USE_SPATIAL_HASHING", false);
            //TODO:判断是否空间加速
            //判断是否用HidersUseFogTexture
            SwitchHidersUseFogTextureMode(HidersUseFogTexture);
            UpdateAllMaterialProperties();
            //更新FowBounds
            FowBoundsUpdated();

            foreach (FogOfWarRevealer revealer in RevealersToRegister)
            {
                if (revealer != null)
                {
                    revealer.RegisterRevealer();
                }
            }
            RevealersToRegister.Clear();
            //注册所有待注册
            foreach (FogOfWarHider hider in HidersToRegister)
            {
                if (hider != null)
                    hider.RegisterHider();
            }
            HidersToRegister.Clear();

        }
        void Cleanup()
        {
            if(FogOfWarMaterial != null)
            {
                Destroy(FogOfWarMaterial);
            }
            if (FogOfWarMaterial != null)
            {
                Destroy(FowTextureMaterial);
            }
            SetFowEffectStrength(0);

            //注销观察者
            for (int i = NumActiveRevealers - 1;i >= 0; i--)
            {
                FogOfWarRevealer revealer = ActiveRevealers[i];
                revealer.DeregisterRevealer();
                RevealersToRegister.Add(revealer);
            }

            //注销所有隐藏者
            for (int i = NumActiveHiders - 1; i >= 0; i--)
            {
                FogOfWarHider hider = ActiveHiders[i];
                hider.DeregisterHider();
                HidersToRegister.Add(hider);
            }

            //释放缓冲区
            if (RevealerDataBuffer != null)
            {
                ActiveRevealerIndicesBuffer.Dispose();
                RevealerInfoBuffer.Dispose();
                RevealerDataBuffer.Dispose();
                AnglesBuffer.Dispose();
            }

            //释放渲染纹理
            if (FOW_RT != null)
            {
                FOW_RT.Release();
                Destroy(FOW_RT);
            }
            //释放异步读取器
            _asyncFogTextureReader?.Dispose();
            _asyncFogTextureReader = null;
            instance = null;
            //TODO:清理空间哈希，暂时不用
        }

        public static float3 UpVector;//上方向向量
        public static float3 ForwardVector;//前方向向量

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
            //创建材质使用指定Shader
            FogOfWarMaterial = new Material(Shader.Find(shaderName));

            InitializeFogProperties(FogOfWarMaterial);
            UpdateMaterialProperties(FogOfWarMaterial);
        }
        //初始化迷雾材质属性
        public void InitializeFogProperties(Material material)
        {
            material.DisableKeyword("IS_2D");
            //material.SetInt("_fowPlane", 1);//测试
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

            BindComputeBuffersToMaterial(material);
            //TODO:绑定空间哈希缓冲区到材质
        }
        // 绑定Buffer地址到材质Shader变量
        public void BindComputeBuffersToMaterial(Material material)
        {
            //绑定Buffer地址到Shader变量，读取变量时直接读到Buffer的地址
            material.SetBuffer(activeRevealerIndicesID, ActiveRevealerIndicesBuffer);
            material.SetBuffer(revealerInfoID, RevealerInfoBuffer);
            material.SetBuffer(revealerDataID, RevealerDataBuffer);
            material.SetBuffer(sightSegmentBufferID, AnglesBuffer);
        }
        //更新材质Shader属性
        public void UpdateMaterialProperties(Material material)
        {
            material.DisableKeyword("HARD");
            material.DisableKeyword("SOFT");
            bool newUsingSoftening = false;//新是否边缘软化
            //在此选择迷雾边缘种类
            switch (FogType)
            {
                case FogOfWarType.Hard: material.EnableKeyword("HARD"); break;
                case FogOfWarType.Soft: material.EnableKeyword("SOFT"); newUsingSoftening = true; break;
            }

            if (UsingSoftening != newUsingSoftening)
            {
                UsingSoftening = newUsingSoftening;
                //要重新计算段视野距离
                for (int i = 0; i < NumActiveRevealers; i++)
                {
                    ActiveRevealers[i].SetCachedRayDistance();
                }
            }

            material.SetInt("BLEED", 0);
            //边缘渗透
            if (AllowBleeding)
            {
                material.SetInt("BLEED", 1);
            }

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

            material.SetInt("_ditherFog", 0);
            if (UseDithering)
            {
                material.SetInt("_ditherFog", 1);
            }
            material.SetFloat("_ditherSize", DitherSize);

            material.SetInt("_invertEffect", 0);
            //TODO
            //TODO:迷雾渐变
            //switch (FogFade)
            //{

            //}

            //根据迷雾模式为material赋值
            material.SetInt("BLEND_MAX", 1);
            switch (BlendType)
            {
                case FogOfWarBlendMode.Max:
                    material.SetInt("BLEND_MAX", 1);
                    break;
                case FogOfWarBlendMode.Additive:
                    material.SetInt("BLEND_MAX", 0);
                    break;
            }

            switch (FogAppearance)
            {
                case FogOfWarAppearance.Solid_Color:
                    break;
                case FogOfWarAppearance.GrayScale:
                    material.SetFloat(saturationStrengthID, SaturationStrength);
                    break;
                case FogOfWarAppearance.Blur:
                    material.SetFloat(blurStrengthID, BlurStrength);
                    material.SetFloat(blurPixelOffsetMinID, Screen.height * (BlurDistanceScreenPercentMin / 100));
                    material.SetFloat(blurPixelOffsetMaxID, Screen.height * (BlurDistanceScreenPercentMax / 100));
                    material.SetInt(blurSamplesID, BlurSamples);
                    material.SetFloat(blurPeriodID, (2 * Mathf.PI) / BlurSamples);
                    break;
                case FogOfWarAppearance.Texture_Sample:
                    material.SetTexture(fowTetureID, FogTexture);
                    material.SetInt("_skipTriplanar", 0);
                    //是否三平面映射
                    if (!UseTriplanar)
                    {
                        material.SetInt("_skipTriplanar", 1);
                        material.SetVector("_fowAxis", (Vector3)UpVector);
                    }
                    material.SetVector(fowTilingID, FogTextureTiling);
                    material.SetVector(fowSpeedID,FogScrollSpeed);
                    break;
                case FogOfWarAppearance.Outline:
                    material.SetFloat("lineThickness", OutlineThickness);
                    break;
            }

            material.DisableKeyword("SAMPLE_REALTIME");
            if (FOWSamplingMode == FogSampleMode.Pixel_Perfect || FOWSamplingMode == FogSampleMode.Both)
            {
                material.EnableKeyword("SAMPLE_REALTIME");
            }
            material.DisableKeyword("SAMPLE_TEXTURE");
            material.DisableKeyword("USE_TEXTURE_BLUR");
            //采样模式
            if (FOWSamplingMode == FogSampleMode.Texture || FOWSamplingMode == FogSampleMode.Both)
            {
                material.SetTexture("_FowRT", FOW_RT);
                material.EnableKeyword("SAMPLE_TEXTURE");

                if (UseConstantBlur)
                {
                    material.EnableKeyword("USE_TEXTURE_BLUR");
                    material.SetFloat("_Sample_Blur_Quality", ConstantTextureBlurQuality);
                    material.SetFloat("_Sample_Blur_Amount", ConstantTextureBlurAmount);
                }
            }

            //TODO:判断material是否等于FowTextureMaterial，暂时不用
            if (material == FowTextureMaterial)
            {
                //material.SetTexture("_FowRT", FOW_RT);
                //material.SetTexture("_FowRT", FogTexture);
                //TODO
                //material.SetFloat("_fadeOutSpeed", RevealerFadeOut ? RevealerFadeOutSpeed : 9999999);
                //material.SetFloat("_fadeInSpeed", RevealerFadeIn ? RevealerFadeInSpeed : 9999999);
                //material.SetFloat("_maxRegrowAmount", MaxFogRegrowAmount);
                material.EnableKeyword("SAMPLE_REALTIME");
                material.DisableKeyword("SAMPLE_TEXTURE");
                material.DisableKeyword("USE_REGROW");
                if (UseRegrow)
                {
                    material.EnableKeyword("USE_REGROW");
                }
            }

            material.DisableKeyword("USE_WORLD_BOUNDS");
            //判断是否再生
            if (UseRegrow)
                material.EnableKeyword("USE_WORLD_BOUNDS");

            material.SetFloat("_worldBoundsInfluence", 0);
            if (UseWorldBounds)
            {
                material.SetFloat("_worldBoundsSoftenDistance", WorldBoundsSoftenDistance);
                material.SetFloat("_worldBoundsInfluence", WorldBoundsInfluence);
            }

            //设置材质边界
            SetMaterialBounds(material);

            //material.SetInt("_fowPlane", 1);
            //material.SetFloat("FowEffectStrength", 1.0f);
        }
        public void UpdateAllMaterialProperties()
        {
            //现在直接设不用Fowtexture
            UsingFowTexture = UseMiniMap || FOWSamplingMode == FogSampleMode.Texture || FOWSamplingMode == FogSampleMode.Both;

            UpdateMaterialProperties(FogOfWarMaterial);
            if (FowTextureMaterial != null)
                UpdateMaterialProperties(FowTextureMaterial);
            foreach (PartialHider hider in PartialHiders) {//这里更新PartialHiderHider
                UpdateMaterialProperties(hider.HiderMaterial);
            }
        }

        // 在所有材质上启用/禁用关键字
        public void EnableKeywordOnAllMaterials(string keyword, bool enabled)
        {
            if (!Application.isPlaying)
                return;

            EnableKeywordOnMaterial(FogOfWarMaterial, keyword, enabled);
            if (FowTextureMaterial != null)
                EnableKeywordOnMaterial(FowTextureMaterial, keyword, enabled);

            foreach (PartialHider hider in PartialHiders)
                EnableKeywordOnMaterial(hider.HiderMaterial, keyword, enabled);

            //SetMaterialBounds();
        }
        public void EnableKeywordOnMaterial(Material material, string keyword, bool enabled)
        {
            if (enabled)
                material.EnableKeyword(keyword);
            else
                material.DisableKeyword(keyword);
        }

        //切换隐藏者使用迷雾纹理模式
        public void SwitchHidersUseFogTextureMode(bool useFogTextureToSeeHiders)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
                return;
#endif
            //是否使用FogTexture纹理采样
            HidersUseFogTexture = useFogTextureToSeeHiders;
            //用Revealer来观察Hiders
            revealerSeesHiders = FOWSamplingMode == FogSampleMode.Pixel_Perfect || !HidersUseFogTexture;

            if (useFogTextureToSeeHiders)
            {
                for (int i = 0; i < NumActiveRevealers; i++)
                    ActiveRevealers[i].HiderSeeker.ClearRevealedList();
            }
            else
            {
                //异步读取
                if (_asyncFogTextureReader != null)
                    _asyncFogTextureReader.UnseeAllHiders();
            }
            //切换异步读取
            //re-initialize or dispose the async texture readback
            ToggleFogTextureAsyncReadbackToCpu(AsyncReadbackFogDataToCpu);
        }
        //切换异步读取
        public void ToggleFogTextureAsyncReadbackToCpu(bool useAsyncReadback)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
                return;
#endif
            AsyncReadbackFogDataToCpu = useAsyncReadback;

            useAsyncReadback |= !revealerSeesHiders;

            //UsingFogAsyncReadback = useAsyncFeedback;

            if (!useAsyncReadback && _asyncFogTextureReader != null)
            {
                _asyncFogTextureReader.UnseeAllHiders();
                _asyncFogTextureReader.Dispose();
                _asyncFogTextureReader = null;
            }
            if (useAsyncReadback && _asyncFogTextureReader == null)
            {
                _asyncFogTextureReader = new AsyncFogTextureReader();
                UpdateHiderSeenThresholdForFogTexture();
            }
        }
        //更新Hider可见阈值
        public void UpdateHiderSeenThresholdForFogTexture()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
                return;
#endif
            if (_asyncFogTextureReader == null)
                return;
            //改变Hider阈值
            _asyncFogTextureReader.HiderSeeingThreshold = 1 - HiderSeenThreshold;
        }
        public const RenderTextureFormat renderTextureFormat = RenderTextureFormat.RHalf;
        public const TextureFormat saveTextureFormat = TextureFormat.RHalf;
        // 初始化迷雾渲染纹理
        public void InitFOWRT()
        {
            var tmp = RenderTexture.active;
            FOW_RT = new RenderTexture(FowResX, FowResY, 0, renderTextureFormat, RenderTextureReadWrite.Linear);
            
            FOW_RT.filterMode = FilterMode.Bilinear;
            FOW_RT.anisoLevel = 1;
            FOW_RT.useMipMap = false;
            FOW_RT.antiAliasing = 1;
            FOW_RT.Create();
            RenderTexture.active = FOW_RT;
            GL.Clear(true, true, new Color(1 - InitialFogExplorationValue, 0, 0, 1 - InitialFogExplorationValue));

            if (UseRegrow)
            {
                FOW_TEMP_RT = new RenderTexture(FOW_RT);
                FOW_TEMP_RT.Create();
            }
            RenderTexture.active = tmp;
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
                        if (revealerSeesHiders)
                        {
                            revealer.RevealHiders();
                        }
                    }
                    break;
                case RevealerUpdateMethod.N_Per_Frame:
                    int index = currentIndex;
                    for (int i = 0; i < Mathf.Clamp(MaxNumRevealersPerFrame, 0, numDynamicRevealers); i++)
                    {
                        index = (index + 1) % NumActiveRevealers;

                        var revealer = ActiveRevealers[index];
                        //非静止观察者不用每帧更新
                        if (!revealer.CurrentlyStaticRevealer)
                            revealer.LineOfSightPhase1();
                        else
                            i--;//静态Revealer不算在更新行列

                        if (revealerSeesHiders)
                            revealer.RevealHiders();
                    }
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
                        for (int i = 0; i < Mathf.Clamp(MaxNumRevealersPerFrame, 0, numDynamicRevealers); i++)
                        {
                            currentIndex = (currentIndex + 1) % NumActiveRevealers;
                            if (!ActiveRevealers[currentIndex].CurrentlyStaticRevealer)
                                ActiveRevealers[currentIndex].LineOfSightPhase2();
                            else
                                i--;
                        }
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
            //TODO:若空间加速，则数据拍平

            //Graphics.Blit(输入，输出，用于处理纹理的材质，执行第n个pass)，用材质处理纹理得到新纹理
            if (UseRegrow)
            {
                //TODO:迷雾重生
                //要通过TEMPRT和RT配合实现
                Graphics.Blit(FOW_RT, FOW_TEMP_RT);//将当前材质复制到TEMP
                Graphics.Blit(FOW_TEMP_RT, FOW_RT, FowTextureMaterial, 0);//更新当前材质
            }
            else
            {
                Graphics.Blit(null,FOW_RT,FowTextureMaterial, 0);
            }

            //异步读取fog数据到CPU
            bool revealHidersWithTexture = !revealerSeesHiders && NumActiveHiders != 0;
            if (AsyncReadbackFogDataToCpu || revealHidersWithTexture)
            {
//#if UNITY_EDITOR
//                TextureHiderSampleProfileMarker.Begin();
//#endif

                _asyncFogTextureReader.Update(FOW_RT);
                if (revealHidersWithTexture)
                    _asyncFogTextureReader.SeekHiders();

//#if UNITY_EDITOR
//                TextureHiderSampleProfileMarker.End();
//#endif
            }
        }
        #endregion

        #region 观察者跟踪

        void SetNumRevealers()
        {
            if(FogOfWarMaterial != null)
            {
                SetNumRevealers(FogOfWarMaterial);
            }
            //此处为设迷雾纹理贴图的Revealer个数
            if (FowTextureMaterial != null)
            {
                SetNumRevealers(FowTextureMaterial);
            }
            foreach (PartialHider hider in PartialHiders)
            {
                SetNumRevealers(hider.HiderMaterial);
            }
        }
        //设置材质Revealer数量属性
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

        public void DeRegisterRevealer(FogOfWarRevealer toRemove)
        {
            int index = toRemove.RevealerArrayPosition;//获取 要注销观察者Active索引 ，也就是观察者ID

            DeregisteredRevealerIDs.Add(toRemove.RevealerGPUDataPosition);//将观察者在缓冲区中 缓冲区数据索引 加入 缓冲区过时数组
            numDeregisteredRevealers++;

            NumActiveRevealers--;//活跃数--，之后注册时会直接覆盖这个位置
            if (!toRemove.CurrentlyStaticRevealer)
            {
                numDynamicRevealers--;
            }

            FogOfWarRevealer toSwap = ActiveRevealers[NumActiveRevealers];//获取最后一个观察者。the last revealer in the buffer
            if (toSwap.RevealerArrayPosition != index)//判断最后一个元素是不是自己。put the LAST active revealer in this slot
            {
                ActiveRevealers[index] = toSwap;//将最后一个元素复制到待注销的位置，覆盖
                toSwap.RevealerArrayPosition = index;//将覆盖者的ID改为待注销位置的ID

                indiciesDataToSet[0] = toSwap.RevealerGPUDataPosition;//临时数组
                ActiveRevealerIndicesBuffer.SetData(indiciesDataToSet, 0, index, 1);//将覆盖者的原ID改为现在的位置index
            }

            SetNumRevealers();//设材质Shader的观察者数
        }
        #endregion
        #region 隐藏者相关
        // 注册隐藏者（由FogOfWarHider调用）
        public int RegisterHider(FogOfWarHider newHider)
        {
#if UNITY_EDITOR
            //RegisterHiderProfileMarker.Begin();
#endif
            int emptySlotID = NumActiveHiders;
            //扩容
            if (ActiveHiders.Length == emptySlotID)
            {
                Array.Resize(ref ActiveHiders, ActiveHiders.Length * 2);
                Array.Resize(ref UnsortedHiders, UnsortedHiders.Length * 2);
            }

            NumActiveHiders++;

            ActiveHiders[emptySlotID] = newHider;
            newHider.HiderArrayPosition = emptySlotID;//设物理索引
            //注册已注销Hider
            int newID = emptySlotID;
            if (numDeregisteredHiders > 0)
            {
                numDeregisteredHiders--;
                newID = DeregisteredHiderIDs[0];
                DeregisteredHiderIDs.RemoveAt(0);
            }

            UnsortedHiders[newID] = newHider;
#if UNITY_EDITOR
            //RegisterHiderProfileMarker.End();
#endif
            return newID;
        }
        // 注销隐藏者
        public void DeRegisterHider(FogOfWarHider toRemove)
        {
#if UNITY_EDITOR
            //DeRegisterHiderProfileMarker.Begin();
#endif      //记录待注销索引
            int index = toRemove.HiderArrayPosition;

            DeregisteredHiderIDs.Add(toRemove.HiderPermanantID);
            numDeregisteredHiders++;

            NumActiveHiders--;
            //交换最后一个和待注销位置
            FogOfWarHider toSwap = ActiveHiders[NumActiveHiders]; //the last hider in the buffer
            if (toSwap.HiderArrayPosition != index) //put the LAST active hider in this slot
            {
                //swap the array position
                ActiveHiders[index] = toSwap;
                toSwap.HiderArrayPosition = index;
            }

#if UNITY_EDITOR
            //DeRegisterHiderProfileMarker.End();
#endif
        }

        #endregion
        //TODO
        #region 边界相关
        public static Vector4 CachedFowShaderBounds;//缓存迷雾边界
        public void FowBoundsUpdated()//取得并更新材质边界
        {
            CachedFowShaderBounds = GetBoundsVectorForShader();
            SetAllMaterialBounds();
        }

        void SetMaterialBounds(Material mat)
        {
            if(mat != null)
            {
                mat.SetVector("_worldBounds", CachedFowShaderBounds);
            }
        }
        private void SetAllMaterialBounds()//设置所有材质边界
        {
            if(FogOfWarMaterial != null)
            {
                SetMaterialBounds(FogOfWarMaterial);
            }
            if(FowTextureMaterial != null)
            {
                SetMaterialBounds(FowTextureMaterial);
            }
        }
        public Vector4 GetBoundsVectorForShader()//取得材质边界
        {
            if (is2D)
            {
                return new Vector4(WorldBounds.size.x, WorldBounds.center.x, WorldBounds.size.y, WorldBounds.center.y);
            }
            switch (GamePlaneOrientation)
            {
                case GamePlane.XZ:return new Vector4(WorldBounds.size.x, WorldBounds.center.x, WorldBounds.size.z, WorldBounds.center.z);
                case GamePlane.XY:return new Vector4(WorldBounds.size.x, WorldBounds.center.x, WorldBounds.size.y, WorldBounds.center.y);
                case GamePlane.YZ:return new Vector4(WorldBounds.size.z, WorldBounds.center.z, WorldBounds.size.z, WorldBounds.center.z);
            }
            return new Vector4(WorldBounds.size.x, WorldBounds.center.x, WorldBounds.size.z, WorldBounds.center.z);
        }
        /// <summary>
        /// Gets the world position of the provided point on the FOW plane
        /// </summary>
        public Vector2 GetFowBoundsPositionFromWorldPosition(Vector3 WorldPosition)
        {
            if (is2D)
                return new Vector2(WorldPosition.x, WorldPosition.y);

            switch (GamePlaneOrientation)
            {
                case GamePlane.XZ: return new Vector2(WorldPosition.x, WorldPosition.z);
                case GamePlane.XY: return new Vector2(WorldPosition.x, WorldPosition.y);
                case GamePlane.YZ: return new Vector2(WorldPosition.z, WorldPosition.y);
            }

            return new Vector2(WorldPosition.x, WorldPosition.z);
        }

        /// <summary>
        /// Translates world position to FOW texture UV
        /// 将世界坐标转换为FOW纹理UV
        /// </summary>
        public static float2 GetFowTextureUVFromWorldPosition(Vector3 WorldPosition)
        {
            var bounds = FogOfWarWorld.CachedFowShaderBounds;
            float2 Position = instance.GetFowBoundsPositionFromWorldPosition(WorldPosition);
            float2 uv = new Vector2((((Position.x - bounds.y) + (bounds.x / 2)) / bounds.x),
                 (((Position.y - bounds.w) + (bounds.z / 2)) / bounds.z));

            return uv;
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
        /// <summary>
        /// Set the Global strength of FOW shaders. Range: 0-1
        /// 设置FOW效果的全局强度（0-1）
        /// </summary>
        public static void SetFowEffectStrength(float strength)
        {
            Shader.SetGlobalFloat(FowEffectStrengthID, strength);
        }

        public FogOfWarAppearance GetFowAppearance()
        {
            return FogAppearance;
        }

        /// <summary>
        /// Samples the fog texture opacity at the given world position
        /// 采样迷雾纹理在点的颜色
        /// </summary>
        public static float SampleFogTextureColorAtPoint(Vector3 WorldPosition)
        {
            Vector2 uv = GetFowTextureUVFromWorldPosition(WorldPosition);

            if (instance._asyncFogTextureReader != null && instance._asyncFogTextureReader.HasData && (instance.AsyncReadbackFogDataToCpu || NumActiveHiders != 0))
                return 1 - instance._asyncFogTextureReader.SampleAsyncData(uv);

            //Debug.Log("taking slow path");
            Color color = SamplePixelSlow(FOW_RT, uv);

            //white = see, black = not see
            return 1 - color.r;
        }
        static Texture2D sampleTex;
        private static Color SamplePixelSlow(RenderTexture rt, Vector2 uv)
        {
            if (rt == null) return Color.magenta;

            int x = Mathf.Clamp((int)(uv.x * rt.width), 0, rt.width - 1);
            int y = Mathf.Clamp((int)(uv.y * rt.height), 0, rt.height - 1);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;

            if (sampleTex == null)
                sampleTex = new Texture2D(1, 1, saveTextureFormat, false, true);
            sampleTex.ReadPixels(new Rect(x, y, 1, 1), 0, 0, false);
            sampleTex.Apply(false, false);

            Color c = sampleTex.GetPixel(0, 0);

            RenderTexture.active = previous;

            return c;
        }
        #endregion

        //this class revealers hiders based off the FOW texture, instead of using revealers directly
        /// <summary>
        /// AsyncFogTextureReader - 异步迷雾纹理读取器
        /// 功能：异步读取GPU上的迷雾纹理到CPU，用于隐藏者检测
        /// sealed无法被继承，重写；IDisposable管理非托管资源释放
        /// </summary>
        public sealed class AsyncFogTextureReader : IDisposable
        {
            public bool HasData;
            public HiderRevealer HiderSeeker;// 隐藏者发现器
            public float HiderSeeingThreshold = .5f;//发现阈值

            NativeArray<half> _front;// 前台数据（当前帧）
            NativeArray<half> _back;// 后台数据（下一帧）
            int _w, _h;//宽高
            bool _requestPending;//等待请求中
            AsyncGPUReadbackRequest _request;//异步GPU回读请求，处理GPU纹理，GPU异步读取数据到CPU

            public AsyncFogTextureReader()
            {
                HiderSeeker = new HiderRevealer();
            }

            public void Update(RenderTexture rt)
            {
                if (rt == null) return;
                // 检查是否需要调整大小
                if (!_front.IsCreated || _w != rt.width || _h != rt.height)
                {
                    if (_requestPending)
                    {
                        _request.WaitForCompletion();
                        _requestPending = false;
                    }
                    Resize(rt.width, rt.height);
                }
                // 检查请求是否完成
                if (_requestPending && _request.done)
                {
                    _requestPending = false;

                    if (!_request.hasError)
                    {
                        (_front, _back) = (_back, _front); //swap front and back
                        HasData = true;
                    }
                }
                // 发起新的异步读取请求
                if (!_requestPending)
                {
                    //_request = AsyncGPUReadback.RequestIntoNativeArray(ref _back, rt, 0);
                    _request = AsyncGPUReadback.RequestIntoNativeArray(
                        ref _back,
                        rt,
                        0,
                        FogOfWarWorld.saveTextureFormat);
                    _requestPending = true;
                }
            }
            // 查找隐藏者（基于迷雾纹理数据）
            public void SeekHiders()
            {
                if (FogOfWarWorld.NumActiveHiders == 0)
                    return;

                if (!HasData) return;
                //遍历Hider
                for (int i = 0; i < FogOfWarWorld.NumActiveHiders; i++)
                {
                    FogOfWarHider hider = FogOfWarWorld.ActiveHiders[i];
                    bool seen = CanSeeHider(hider);
                    HiderSeeker.ProcessSeen(hider, seen);
                }
            }
            //此Hider是否可见
            bool CanSeeHider(FogOfWarHider hider)
            {
                var bounds = FogOfWarWorld.CachedFowShaderBounds;

                for (int i = 0; i < hider.SamplePoints.Length; i++)
                {
                    float3 worldPos = hider.SamplePoints[i].position;
                    float2 uv = FogOfWarWorld.GetFowTextureUVFromWorldPosition(worldPos);

                    float sample = SampleAsyncData(uv);
                    //若样本阈值小于Hider可见阈值则判断为可见
                    if (sample < HiderSeeingThreshold)
                        return true;
                }

                return false;
            }

            public half SampleAsyncData(float2 uv)
            {
                //uv.y = 1 - uv.y;

                int x = Mathf.Clamp((int)(uv.x * _w), 0, _w - 1);
                int y = Mathf.Clamp((int)(uv.y * _h), 0, _h - 1);

                return _front[y * _w + x];
            }

            void Resize(int w, int h)
            {
                if (_front.IsCreated) _front.Dispose();
                if (_back.IsCreated) _back.Dispose();

                _w = w;
                _h = h;
                int size = w * h;
                _front = new NativeArray<half>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                _back = new NativeArray<half>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                HasData = false;
            }

            public void UnseeAllHiders()
            {
                HiderSeeker.ClearRevealedList();
            }

            public void Dispose()
            {
                HiderSeeker?.ClearRevealedList();
                if (_requestPending)
                {
                    _request.WaitForCompletion();
                    _requestPending = false;
                }

                if (_front.IsCreated) _front.Dispose();
                if (_back.IsCreated) _back.Dispose();
                HasData = false;
            }
        }
    }
}
