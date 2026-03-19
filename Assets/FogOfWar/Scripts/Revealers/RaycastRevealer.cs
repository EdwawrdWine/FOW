using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using FOW;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace FOW
{
    public abstract class RaycastRevealer : FogOfWarRevealer
    {
        #region 数据
        [SerializeField] protected LayerMask ObstacleMask;  //障碍层，作者新功能没做完todo: re-setup jobs when this changes

        [FormerlySerializedAs("QualityPreset")]
        [SerializeField] public RaycastRevealerOcclusionQualityPreset OcclusionQuality = RaycastRevealerOcclusionQualityPreset.HighResolution;

        [FormerlySerializedAs("RaycastResolution")]
        [SerializeField] protected float raycastResolution = .5f;//2°1射线

        [Range(0, 10)]
        [SerializeField] public int NumExtraIterations = 4;//额外迭代轮数

        [Range(1, 5)]
        [FormerlySerializedAs("NumExtraRaysOnIteration")]
        [SerializeField] protected int numExtraRaysOnIteration = 3;//迭代中额外射线

        [Tooltip("Should this revealer find the edges of objects?.")]
        [SerializeField] public bool ResolveEdge = true;
        [Range(1, 30)]
        [Tooltip("Higher values will lead to more accurate edge detection, especially at higher distances. however, this will also result in more raycasts.")]
        [SerializeField] public int MaxEdgeResolveIterations = 10;

        //[Header("Technical Variables")]
        [Space(5)]
        [Range(.001f, 1)]
        [Tooltip("Lower values will lead to more accurate edge detection, especially at higher distances. however, this will also result in more raycasts.")]
        [SerializeField] protected float MaxAcceptableEdgeAngleDifference = .005f;
        [Range(.001f, 1)]
        [FormerlySerializedAs("EdgeDstThreshold")]
        [SerializeField] protected float edgeDstThreshold = 0.1f;
        //[SerializeField] protected float DoubleHitMaxDelta = 0.1f;
        [FormerlySerializedAs("DoubleHitMaxAngleDelta")]
        [SerializeField] protected float doubleHitMaxAngleDelta = 15;
        #endregion

        #region 数据结构

        public enum RaycastRevealerOcclusionQualityPreset
        {
            Custom = 0,
            ExtraLargeScaleRTS = 1,
            LargeScaleRTS = 2,
            MediumScaleRTS = 3,
            SmallScaleRTS = 4,
            HighResolution = 5,
            OverkillResolution = 6,
        };

        [StructLayout(LayoutKind.Sequential)]
        public struct SightSegment
        {
            public float2 Point;//起始点
            public float2 Direction;

            public float Radius;
            public float Angle;
            public bool DidHit;

            public SightSegment(float rad, float ang, bool hit, float2 point, float2 dir)
            {
                Radius = rad;
                Angle = ang;
                DidHit = hit;
                Point = point;
                Direction = dir;
            }
        }

        public class SightIteration
        {
            public NativeArray<float> RayAngles;//射线角度
            public NativeArray<bool> Hits;//是否击中
            public NativeArray<float> Distances;//射线距离
            public NativeArray<float2> Points;//终点
            public NativeArray<float2> Directions;
            public NativeArray<float2> Normals;//击中面法线

            public NativeArray<float2> NextPoints;

            public void InitializeStruct(int NumSteps)
            {
                RayAngles = new NativeArray<float>(NumSteps, Allocator.Persistent);
                Hits = new NativeArray<bool>(NumSteps, Allocator.Persistent);
                Distances = new NativeArray<float>(NumSteps, Allocator.Persistent);
                Points = new NativeArray<float2>(NumSteps, Allocator.Persistent);
                Directions = new NativeArray<float2>(NumSteps, Allocator.Persistent);
                Normals = new NativeArray<float2>(NumSteps, Allocator.Persistent);
                NextPoints = new NativeArray<float2>(NumSteps, Allocator.Persistent);
            }
            public void DisposeStruct()
            {
                RayAngles.Dispose();
                Distances.Dispose();
                Hits.Dispose();
                Points.Dispose();
                Directions.Dispose();
                Normals.Dispose();
                NextPoints.Dispose();
            }
        }

        //预测下个点击中位置Job，判断是否需要边缘细分
        [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low, OptimizeFor = OptimizeFor.Performance)]
        public struct CalculateNextPointsAndAngleConditions : IJobFor
        {
            //used in next point calculations
            public float AngleStep;//步角
            public float SStep, CStep;//步角正余弦

            //used in condition calculations
            public float CosDoubleHit;//预测和实际法线夹角判断阈值
            public float SignEps;//浮点精度容错值？
            public float EdgeDstThresholdSq;//边缘阈值平方
            public bool AddCorners;//是否拐角检测，暂时可不用

            //====此下为原始射线检测数据
            //[ReadOnly] public NativeArray<SightRay> rays;
            [ReadOnly] public NativeArray<float> Distances;
            [ReadOnly] public NativeArray<float2> Points;
            [ReadOnly] public NativeArray<float2> Normals;      //unit
            [ReadOnly] public NativeArray<float2> Directions;   //unit
            [ReadOnly][NativeDisableParallelForRestriction] public NativeArray<bool> Hits;

            [WriteOnly] public NativeArray<float2> ExpectedNextPoints;//预测下一个击中点
            [WriteOnly][NativeDisableParallelForRestriction] public NativeArray<bool> IterateConditions;//记录是否需要边缘细分
            public void Execute(int id)
            {
                float2 point = Points[id];
                float2 normal = Normals[id];
                float2 dir = Directions[id];
                float dist = Distances[id];

                FogMath2D.PredictNextPoint(point, normal, dir, dist, SStep, CStep, out float2 nextPoint);
                ExpectedNextPoints[id] = nextPoint;
                //若第一条射线不会出现和前一条射线间有边缘，因为没有上一条射线
                if (id == 0) { IterateConditions[0] = false; return; }

                bool hitCurr = Hits[id];
                bool hitPrev = Hits[id - 1];
                
                if (!((hitPrev) | (hitCurr)))
                {
                    //若前和本射线都无击中，不用细分
                    IterateConditions[id] = false;
                    return;
                }

                if (hitPrev != hitCurr)
                {
                    //若不一样，要细分
                    IterateConditions[id] = true;
                    return;
                }

                float2 prevPoint = Points[id - 1];
                float2 prevNormal = Normals[id - 1];
                float2 prevDir = Directions[id - 1];
                float prevDist = Distances[id - 1];
                //用上个射线的数据计算上个射线预测的当前射线击中点
                //不使用数组内点计算原因是是并行计算，完成时间不是顺序
                FogMath2D.PredictNextPoint(prevPoint, prevNormal, prevDir, prevDist, SStep, CStep, out float2 expectedPointFromPrev);

                //bool distanceCondition = math.distancesq(Points[id], expectedPointFromPrev) > EdgeDstThresholdSq;
                float2 delta = point - expectedPointFromPrev;//实际击中点和预期点的差
                float distSq = math.dot(delta, delta);//平方
                bool distanceCondition = distSq > EdgeDstThresholdSq;//距离差太大，表示不是同一个碰撞物体，或是物体边缘，标记需要细分

                bool angleCondition = math.dot(normal, prevNormal) < CosDoubleHit;//角度差太大

                bool sample = distanceCondition | angleCondition;

                if (!AddCorners & angleCondition & !distanceCondition)
                {
                    float crossZ = normal.x * prevNormal.y - normal.y * prevNormal.x;
                    bool positiveAngle = crossZ > SignEps;
                    if (positiveAngle)
                        sample = false;
                }

                IterateConditions[id] = sample;//记录是否要细分迭代
            }
        }

        //解析
        private static SightIteration[] _iterationPool;//迭代体池
        private static int _sightIterationPoolIndex;//池子索引
        private static SightIteration CreateNewExtraIteration()
        {
            SightIteration newInstance = new SightIteration();
            newInstance.InitializeStruct(7);    //5 max rays per extra iteration, plus 2 (edges)
            return newInstance;
        }
        static void DoublePoolSize()
        {
            int newSize = _iterationPool.Length * 2;
            var newPool = new SightIteration[newSize];

            for (int i = 0; i < _iterationPool.Length; i++)
            {
                newPool[i] = _iterationPool[i];
            }

            for (int i = _iterationPool.Length; i < newSize; i++)
            {
                newPool[i] = CreateNewExtraIteration();
            }

            _iterationPool = newPool;
            //Debug.Log("doubled");
        }
        private static SightIteration GetSubIteration()
        {//递归太深，扩容
            if (_sightIterationPoolIndex >= _iterationPool.Length)
                DoublePoolSize();
            //返回当前所索引对应的迭代体
            return _iterationPool[_sightIterationPoolIndex++];
            //if (SubIterations.Count > 0)
            //    return SubIterations.Pop();
            //SightIteration newInstance = CreateNewExtraIteration();
            //return newInstance;
        }

        //射线
        [StructLayout(LayoutKind.Sequential)]
        public struct SightRay
        {
            public float2 point;
            public float2 normal;
            public float2 direction;
            public float distance;
            public float angle;
            public bool hit;

            public void SetData(bool _hit, float2 _point, float _distance, float2 _normal, float2 _direction)
            {
                hit = _hit;
                point = _point;
                distance = _distance;
                normal = _normal;
                direction = _direction;
            }
        }
        #endregion

        #region Unity
        static bool quitSubscribed = false;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void OnLoad()
        {
            if (_iterationPool != null)
            {
                foreach (SightIteration s in _iterationPool)
                {
                    if (s != null && s.RayAngles.IsCreated)
                        s.DisposeStruct();
                }
            }

            _iterationPool = new SightIteration[1000];
            for (int i = 0; i < _iterationPool.Length; i++)
                _iterationPool[i] = CreateNewExtraIteration();

            _sightIterationPoolIndex = 0;

            //Application.quitting -= OnShutDown;
            if (!quitSubscribed)
                Application.quitting += OnShutDown;
            quitSubscribed = true;
        }

        static void OnShutDown()
        {
            foreach (SightIteration s in _iterationPool)
            {
                if (s.RayAngles.IsCreated)
                    s.DisposeStruct();
            }
            _iterationPool = null;

            //foreach (SightIteration s in SubIterations)
            //    s.DisposeStruct();
            //SubIterations.Clear();
        }
        #endregion

        //protected SightIteration Firstiteration;//视野射线结构

        protected int CommandsPerJob;//每个Job要计算的射线数
        protected JobHandle PreReqJobHandle;//Vector2DataJob句柄，在3D中第一迭代赋值

        protected int FirstIterationStepCount;//步数，固定的射线数
        private float FirstIterationAngleStep;//步长

        //设置每段视野并上传Data到DataBuffer
        void SetData()
        {
            for(int i = 0;i < NumberOfPoints; i++)
            {
                ref SightSegment segment = ref ViewPoints[i];
                OutputDirections[i] = segment.Direction;//方向
                OutputDistances[i] = segment.Radius + math.select(1f, 0f, segment.DidHit);//半径，是否碰撞
            }

            ApplyData();//Revealer中
        }


        protected float FirstRayAngle;
        void CalculateRevealerInitialValues()
        {
            SetCachedForward();
            //GetRotation得到的是Unity角度，-变成普通角度，+90度将x方向变成以z为正方向
            FirstRayAngle = ((-GetEyeRotation() + 360 + 90) % 360) - halfViewAngle;
        }
        //添加射线数据，将射线数据保存在ViewPoints
        private float lastAddedRayAngle;
        private float MaxSegmentDeltaAngle;
        protected void AddViewPoint(bool hit,float distance,float angle,float step,float2 normal,float2 point,float2 dir)
        {
            if(NumberOfPoints == ViewPoints.Length)
            {
                Debug.LogError("段Buffer满了，增加最大段数");
                return;
            }
            int idx = NumberOfPoints++;//射线数++
            ref var vp = ref ViewPoints[idx];//引用别名
            vp.DidHit = hit;
            vp.Radius = distance;
            vp.Angle = angle;
            vp.Point = point;
            vp.Direction = dir;

            EdgeAngles[idx] = -step;
            EdgeNormals[idx] = normal;
            lastAddedRayAngle = angle;
        }
        //参数：迭代结构体，本层步角，本层射线数，迭代次数，是否是第一次迭代；将所有迭代完的射线加入ViewPoint中存储，并细分，细分的额外射线也加入
        //遍历射线结果决定是否要插入新细分点，将细分点按顺序加入ViewPoints
        void SortData(ref SightIteration iteration, float angleStep, int iterationSteps, int iterationNumber, bool isFirstIteration)
        {
            //这里都是NativeArray数组
            var hits = iteration.Hits;
            var distances = iteration.Distances;
            var points = iteration.Points;
            var nextPoints = iteration.NextPoints;
            var normals = iteration.Normals;
            var rayAngles = iteration.RayAngles;
            var dirs = iteration.Directions;
            //检测是否到达最后一次迭代
            bool isLastIteration = iterationNumber == NumExtraIterations;
            //遍历当前层所有射线段
            for(int i = 1; i < iterationSteps; i++)
            {
                #region 计算是否需要发射额外射线
                bool addViewPoint;//是否要额外射线
                //如果不是第一次迭代，计算
                if (!isFirstIteration)
                {
                    bool hitCurr = hits[i];
                    bool hitPrev = hits[i - 1];
                    //如果两射线击中情况一样直接返回
                    if (!(hitPrev | hitCurr))
                    {
                        continue;
                    }
                    //addViewPoint = CheckIterateCondition(points[i], nextPoints[i - 1], normals[i], normals[i - 1], hitCurr, hitPrev);
                    //输入当前点point[i]和预测点nextPoint[i-1]
                    float2 currentPoint = points[i];
                    float2 expectedPoint = nextPoints[i - 1];
                    float2 currentNormal = normals[i];
                    float2 previousNormal = normals[i - 1];
                    //这里工具类判断是否要细分
                    FogMath2D.CheckIterateCondition(
                        in currentPoint,
                        in expectedPoint,
                        in currentNormal,
                        in previousNormal,
                        hitCurr,
                        hitPrev,
                        cosDouble,
                        edgeDstThresholdSq,
                        AddCorners,
                        out addViewPoint
                    );
                }
                else
                {
                    //是第一次迭代，直接查表是否要细分
                    addViewPoint = FirstIterationConditions[i];//第一次迭代通过之前算出来的是否要细分判断
                    if (!addViewPoint && (rayAngles[i] + FirstIterationAngleStep) - lastAddedRayAngle >= MaxSegmentDeltaAngle) //segments > 180 degrees fail in the fog shader
                        AddViewPoint(hits[i], distances[i], rayAngles[i], angleStep, normals[i], points[i], dirs[i]);
                }
                //===================================================================================
                //此下为逻辑2
                AnyHits |= addViewPoint;
                if (!addViewPoint)
                {
                    continue;
                }
                int prevIdx = i - 1;
                //若到达递归最大深度，直接把prevIdx和i加入，形成缺口
                if (isLastIteration)
                {
                    //bool isFirstPointOfFirstIteration = isFirstIteration && i == 1;
                    //if (!isFirstPointOfFirstIteration) //this ONLY prevents the first element from being added twice... perhaps could be optimized lol.. edit: not even needed?
                    AddViewPoint(hits[prevIdx], distances[prevIdx], rayAngles[prevIdx], -angleStep, normals[prevIdx], points[prevIdx], dirs[prevIdx]);
                    AddViewPoint(hits[i], distances[i], rayAngles[i], angleStep, normals[i], points[i], dirs[i]);
                }
                else
                {//未到达最大深度
                    int nextIterationNumber = iterationNumber + 1;//下次迭代深度
                    float newAngleStep = iterationAngleSteps[nextIterationNumber];//获取下次迭代要用的步角

                    float initalAngle = rayAngles[prevIdx];//开始角，选上一个角

                    //Profiler.BeginSample("gather iteration");
                    //得到新迭代结构体，在i-1到i间发射新射线
                    SightIteration newIter = Iterate(nextIterationNumber, initalAngle, newAngleStep, ref iteration, i - 1);
                    //Profiler.EndSample();
                    //用新结构体迭代
                    SortData(ref newIter, newAngleStep, IterationRayCount, nextIterationNumber, false);
                }
                #endregion
            }
        }
        protected abstract void RayCast(float angle, ref SightRay ray);//3D类
        protected SightRay currentRay;//当前射线
        //迭代函数:迭代次数，左边角，步数，引用上次迭代，上次迭代i
        private SightIteration Iterate(int iterNumber, float initialAngle, float angleStep, ref SightIteration PreviousIteration, int PrevIterStartIndex)
        {
#if UNITY_EDITOR
            //if (ProfileExtraIterations && ProfileRevealers)
            //    Profiler.BeginSample($"Iteration {iterNumber + 1}");
#endif
            SightIteration iter = GetSubIteration();
            //InUseIterations.Push(iter);
            //float step = angleStep / (IterationRayCount + 1);
            //step = angleStep;
            //将第一个射线数据设为上次迭代细分左射线
            iter.RayAngles[0] = PreviousIteration.RayAngles[PrevIterStartIndex];
            iter.Hits[0] = PreviousIteration.Hits[PrevIterStartIndex];
            iter.Distances[0] = PreviousIteration.Distances[PrevIterStartIndex];
            iter.Points[0] = PreviousIteration.Points[PrevIterStartIndex];
            iter.Directions[0] = PreviousIteration.Directions[PrevIterStartIndex];
            iter.Normals[0] = PreviousIteration.Normals[PrevIterStartIndex];

            //float stepRad = math.radians(angleStep);
            //float sStep, cStep; math.sincos(stepRad, out sStep, out cStep);
            float sStep = iterationSinSteps[iterNumber];
            float cStep = iterationCosSteps[iterNumber];
            //预测下个点，实为i=1点的预测点
            FogMath2D.PredictNextPoint(iter.Points[0], iter.Normals[0], iter.Directions[0], iter.Distances[0], sStep, cStep, out float2 res);
            iter.NextPoints[0] = res;//记录的是1点的预测点

            int rayCountMinusOne = IterationRayCount - 1;//本层迭代射线数，因为0射线已经记录了
            float currentAngle = initialAngle + angleStep;//下一个角
            #region 计算额外射线
            for (int i = 1; i < rayCountMinusOne; i++)
            {
                //单条射线检测
                RayCast(currentAngle, ref currentRay);
                Debug.DrawRay(EyePosition, DirFromAngle(currentAngle) * 10, Color.red);
#if UNITY_EDITOR
                //if (DebugMode && DrawIteritiveRays)
                //{
                //    Debug.DrawRay(EyePosition, DirFromAngle(currentAngle) * 10, Color.red);
                //    //Debug.DrawRay(EyePosition, DirFromAngle(currentRay.angle, true) * 10, Color.red);
                //}
#endif
                iter.RayAngles[i] = currentRay.angle;
                iter.Hits[i] = currentRay.hit;
                iter.Distances[i] = currentRay.distance;
                iter.Points[i] = currentRay.point;
                iter.Directions[i] = currentRay.direction;
                iter.Normals[i] = currentRay.normal;
                //记录下一个预测点
                FogMath2D.PredictNextPoint(iter.Points[i], iter.Normals[i], iter.Directions[i], iter.Distances[i], sStep, cStep, out res);
                iter.NextPoints[i] = res;
                currentAngle += angleStep;//下一个角
            }
            #endregion

            //将最后一条射线数据设为上次迭代的细分右射线
            int lastIdx = PrevIterStartIndex + 1;
            iter.RayAngles[rayCountMinusOne] = PreviousIteration.RayAngles[lastIdx];
            iter.Hits[rayCountMinusOne] = PreviousIteration.Hits[lastIdx];
            iter.Distances[rayCountMinusOne] = PreviousIteration.Distances[lastIdx];
            iter.Points[rayCountMinusOne] = PreviousIteration.Points[lastIdx];
            iter.Directions[rayCountMinusOne] = PreviousIteration.Directions[lastIdx];
            iter.Normals[rayCountMinusOne] = PreviousIteration.Normals[lastIdx];
            iter.NextPoints[rayCountMinusOne] = PreviousIteration.NextPoints[lastIdx];

#if UNITY_EDITOR
            //if (DebugMode && DrawIteritiveRays)
            //{
            //    Debug.DrawRay(EyePosition, DirFromAngle(initialAngle + angleStep * 0) * 10, Color.red);
            //    Debug.DrawRay(EyePosition, DirFromAngle(initialAngle + angleStep * (IterationRayCount - 1)) * 10, Color.red);
            //    //Debug.DrawRay(EyePosition, DirFromAngle(currentRay.angle) * 10, Color.red);
            //}

            //if (ProfileExtraIterations && ProfileRevealers)
            //    Profiler.EndSample();
#endif
            return iter;
        }
        #region 重写
        //结尾是数字1不是字母l
        public override void LineOfSightPhase1()
        {
            base.LineOfSightPhase1();
            //小写的use才保存数据
            //判断是否启用遮挡
            if (!useOcclusion)
            {
                //不启用遮挡
                //若是圆形视野
                if (CircleIsComplete)
                {
                    SetData();
                    return;
                }
                CalculateRevealerInitialValues();//计算FirstRayAngle
                float midAngle = FirstRayAngle + halfViewAngle;//中间角
                float lastAngle = FirstRayAngle + viewAngle;//终点角

                FirstRayAngle = math.radians(FirstRayAngle);
                ViewPoints[0].Direction = new float2(math.cos(FirstRayAngle), math.sin(FirstRayAngle));
                ViewPoints[0].DidHit = false;
                ViewPoints[0].Radius = TotalRevealerRadius;

                midAngle = math.radians(midAngle);
                ViewPoints[1].Direction = new float2(math.cos(midAngle), math.sin(midAngle));
                ViewPoints[1].DidHit = false;
                ViewPoints[1].Radius = TotalRevealerRadius;

                lastAngle = math.radians(lastAngle);
                ViewPoints[2].Direction = new float2(math.cos(lastAngle), math.sin(lastAngle));
                ViewPoints[2].DidHit = false;
                ViewPoints[2].Radius = TotalRevealerRadius;
                NumberOfPoints = 3;//3段

                #region 画射线
                //画出射线，但是不是很好用
                //for(int i = 0; i < 3; i++) {

                //    Vector3 dir3D = new Vector3(ViewPoints[i].Direction.x, 0, ViewPoints[i].Direction.y);
                //    Vector3 endPoint = transform.position + dir3D * TotalRevealerRadius;
                //    Debug.DrawLine(transform.position, endPoint, Color.red);
                //}

                //for (int i = 0; i < 3; i++)
                //{

                //    Vector3 dir3D = new Vector3(ViewPoints[i].Direction.x, 0, ViewPoints[i].Direction.y);
                //    //Vector3 endPoint = transform.position + dir3D * TotalRevealerRadius;
                //    Vector3 startPos = Get3Dfrom2D(ViewPoints[i].Point);
                //    Debug.DrawRay(EyePosition, dir3D * TotalRevealerRadius, Color.red);
                //}
                #endregion

                SetData();
                return;
            }

            CalculateRevealerInitialValues();//计算FirstRayAngle，设置正方向
            //第一轮迭代检测，后台运算射线，算完后传给PreReqJobHandle
            IterationOne(FirstRayAngle, FirstIterationAngleStep);

            //IterationOne的Job结束后再开始，处理结果是否hit，hit在哪
            //读取RaycastHit结果，hit就设为ViewRadius，没hit就设为hit.distance，边缘检测预判，比较和上一条射线的击中情况，若是，标记Condtions数组，此处有边缘下次细分
            FirstIterationPointsAndConditionsJobHandle = FirstIterationPointsAndConditionsJob.ScheduleParallel(FirstIterationStepCount, CommandsPerJob, PreReqJobHandle);
            JobHandle.ScheduleBatchedJobs();//立刻将排队的线程发给工作线程，马上启动
        }
        protected bool AnyHits;//有无命中
        public override void LineOfSightPhase2()
        {
            if (!useOcclusion)
            {
                return;
            }
            
            FirstIterationPointsAndConditionsJobHandle.Complete();//等待计算边缘细分结束
            //添加射线
            AddViewPoint(FirstIteration.Hits[0], FirstIteration.Distances[0], FirstIteration.RayAngles[0], 0, FirstIteration.Normals[0], FirstIteration.Points[0], FirstIteration.Directions[0]);

            AnyHits = false;
            //在此迭代细分并记录射线数据，从第一层迭代开始
            SortData(ref FirstIteration, FirstIterationAngleStep, FirstIterationStepCount, 0, true);
            _sightIterationPoolIndex = 0;//迭代体数组索引置为0，复用迭代体，为下次Line2准备
            //若0次命中且视野为360度，直接渲染圆形视野
            if(!AnyHits && CircleIsComplete)
            {
                NumberOfPoints = 0;
                SetData();
                return;
            }
            //最后一射线存储
            int lastIndex = FirstIterationStepCount - 1;
            AddViewPoint(FirstIteration.Hits[lastIndex], FirstIteration.Distances[lastIndex], FirstIteration.RayAngles[lastIndex], 0, FirstIteration.Normals[lastIndex], FirstIteration.Points[lastIndex], FirstIteration.Directions[lastIndex]);

            if (ResolveEdge)
            {
                FindEdges();
            }

            SetData();
        }

        //============================================================================
        [NonSerialized] public SightSegment[] ViewPoints;//所有射线信息
        protected float[] EdgeAngles;//所有射线覆盖角度，实则为第一次迭代计算出的每层迭代步角
        protected float2[] EdgeNormals;//所有射线击中面法线
        protected override void SetupOnRegister()
        {
            //实例化细化边缘要用的数据
            ViewPoints = new SightSegment[OutputDirections.Length];//发送到着色器的最终输出片段设置此处Length似乎就是maxPossibleSegment
            EdgeAngles = new float[OutputDirections.Length];//边缘细化数据角度
            EdgeNormals = new float2[OutputDirections.Length];//边缘细化数据法线
        }
        //============================================================================
        //解析这部分代码
        protected float FirstIterationAngleStepRadians, SinStep, CosStep;//第一迭代的角度步长、正弦、余弦
        private float cosDouble;
        protected float edgeDstThresholdSq;
        protected int IterationRayCount;//每轮迭代射线数

        private float invIterationRayCountMinusOne;//射线数-1的倒数，快速除法
        //各次迭代角度步角、正余弦数组
        private float[] iterationAngleSteps;
        private float[] iterationSinSteps;
        private float[] iterationCosSteps;

        //第一迭代的Job和Job句柄
        //RevealerValueChanged中赋值
        protected CalculateNextPointsAndAngleConditions FirstIterationPointsAndConditionsJob;
        protected JobHandle FirstIterationPointsAndConditionsJobHandle;
        //是否初始化
        protected bool Initialized;
        //第一迭代核心数据结构（存储第一次所有射线距离、点、法线）
        protected SightIteration FirstIteration;
        //上次第一迭代的步数（检测是否要重新初始化）
        protected int PreviousFirstIterationStepCount;
        //第一迭代条件数组
        public NativeArray<bool> FirstIterationConditions;

        protected abstract void _InitRevealer(int StepCount);//3D中重写
        protected abstract void _CleanupRaycastRevealer();//3D中重写

        void CleanupRaycastRevealer()
        {
            if (Initialized)
            {
                //若已初始化，先完成Job，后完成第一迭代
                PreReqJobHandle.Complete();
                FirstIterationPointsAndConditionsJobHandle.Complete();
            }
            //确认Job完成
            FirstIterationPointsAndConditionsJobHandle.Complete();
            FirstIterationPointsAndConditionsJobHandle = default;
            //标记为未初始化
            Initialized = false;
            //释放SightInteration结构体实例：第一迭代
            if (FirstIteration != null)
            {
                FirstIteration.DisposeStruct();
                FirstIteration = null;
            }
            //释放第一迭代条件
            if (FirstIterationConditions.IsCreated)
                FirstIterationConditions.Dispose();
            _CleanupRaycastRevealer();//释放RaycastCommands，RaycastHits数组
        }
        protected override void CleanupRevealer()
        {
            CleanupRaycastRevealer();
        }

        //初始化射线Revealer
        void InitRaycastRevealer(int StepCount,float AngleStep)
        {
            //if (FirstIteration.Distances.IsCreated)
            //若第一迭代已存在，清理资源
            if (FirstIteration != null)
                CleanupRaycastRevealer();
            //InitialPoints = new SightRay[StepCount];
            //记录当前步数（射线数）
            PreviousFirstIterationStepCount = StepCount;
            //初始化第一迭代
            FirstIteration = new SightIteration();
            FirstIteration.InitializeStruct(StepCount);
            //初始化第一迭代条件（是否要检测边缘）
            FirstIterationConditions = new NativeArray<bool>(StepCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            //初始化第一迭代Job（单条射线）
            FirstIterationPointsAndConditionsJob = new CalculateNextPointsAndAngleConditions()
            {
                Distances = FirstIteration.Distances,
                Points = FirstIteration.Points,
                Normals = FirstIteration.Normals,
                Directions = FirstIteration.Directions,
                Hits = FirstIteration.Hits,
                ExpectedNextPoints = FirstIteration.NextPoints,
                IterateConditions = FirstIterationConditions
            };
            //设为已初始化
            Initialized = true;
            _InitRevealer(StepCount);//初始化两个Job
        }
        //Revealer参数变化更新
        protected override void RevealerValuesChanged()
        {
            base.RevealerValuesChanged();
            //=====================================================================
            //此下部分是为了边缘细分做的准备工作
            //射线发射以中轴线为0，向左右边界平均发射射线，所以角数=射线数-1
            //计算第一迭代步数(发射射线数)、步长。步数至少为2
            FirstIterationStepCount = Mathf.Max(2, Mathf.CeilToInt(viewAngle * raycastResolution));//角数？
            FirstIterationAngleStep = viewAngle / (FirstIterationStepCount - 1);//底数为射线数-1，因为角比线少1
            FirstIterationAngleStepRadians = math.radians(FirstIterationAngleStep);//角度转弧度
            math.sincos(FirstIterationAngleStepRadians, out SinStep, out CosStep);
            //计算双命中余弦值判断角度阈值
            cosDouble = math.cos(math.radians(doubleHitMaxAngleDelta));
            //处理边缘距离阈值
            edgeDstThreshold = Mathf.Max(.001f, edgeDstThreshold);
            edgeDstThresholdSq = edgeDstThreshold * edgeDstThreshold;
            //计算迭代射线数量，+2为基础射线
            IterationRayCount = numExtraRaysOnIteration + 2;
            invIterationRayCountMinusOne = 1f / (IterationRayCount - 1);//用来计算新步角，倒数快速乘法

            int maxIterations = NumExtraIterations + 1;//总迭代轮数，就是将一个角作n次细分
            //若未初始化数组或长度不足，重新初始化
            if (iterationAngleSteps == null || iterationAngleSteps.Length < maxIterations)
            {
                iterationAngleSteps = new float[maxIterations];
                iterationSinSteps = new float[maxIterations];
                iterationCosSteps = new float[maxIterations];
            }
            //初始化第0轮步角，sin，cos
            iterationAngleSteps[0] = FirstIterationAngleStep;
            iterationSinSteps[0] = SinStep;
            iterationCosSteps[0] = CosStep;
            //计算后续迭代步角（每轮步角 = 上轮/（射线数-1））
            float currentAngleStep = FirstIterationAngleStep;
            for (int i = 1; i < maxIterations; i++)
            {
                currentAngleStep *= invIterationRayCountMinusOne;//计算下一次迭代的步长
                iterationAngleSteps[i] = currentAngleStep;//存起来Line2中调用

                float stepRad = math.radians(currentAngleStep);
                math.sincos(stepRad, out iterationSinSteps[i], out iterationCosSteps[i]);
            }
            //计算每个并行Job要计算的射线数
            CommandsPerJob = ComputeBatchSize(FirstIterationStepCount);

            if (!Initialized || FirstIteration == null || FirstIteration.RayAngles == null || PreviousFirstIterationStepCount != FirstIterationStepCount)
            {
                //初始化迭代结构体
                InitRaycastRevealer(FirstIterationStepCount, FirstIterationAngleStep);
            }

            //set jobs values
            FirstIterationPointsAndConditionsJob.SStep = SinStep;
            FirstIterationPointsAndConditionsJob.CStep = CosStep;
            FirstIterationPointsAndConditionsJob.CosDoubleHit = cosDouble;
            FirstIterationPointsAndConditionsJob.SignEps = 1e-8f;
            FirstIterationPointsAndConditionsJob.EdgeDstThresholdSq = edgeDstThresholdSq;
            FirstIterationPointsAndConditionsJob.AddCorners = addCorners;
        }
        #endregion
        
        protected static int ComputeBatchSize(int count)
        {
            int workers = math.max(1, Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount);
            int targetJobs = workers * 5;
            if (count <= 256) return count;
            int batch = count / math.max(1, targetJobs);
            batch = math.max(32, (batch + 31) & ~31);
            return math.min(256, batch);
        }
        //寻找边缘，二分修改现有射线位置，找到墙角
        private void FindEdges()
        {//遍历所有射线
            for (int i = 0; i < NumberOfPoints; i++)
            {
                //引用
                ref SightSegment segment = ref ViewPoints[i];
                ref float2 edgeNormal = ref EdgeNormals[i];
                //初始化起始角
                float currentAngle = segment.Angle;
                //设初始步长，为此射线覆盖角度一半
                float angleAdd = EdgeAngles[i] * 0.5f;  //always the same length, only thing that changes is the sign. can probably optimize here.
                //Debug.Log(angleAdd);

                currentAngle += angleAdd;//二分
                //for (int r = 0; r < MaxEdgeResolveIterations; r++)
                //最大细分精度MaxEdgeResolveIterations次二分
                for (int r = 1; r < MaxEdgeResolveIterations - 1; r++)  //angleAdd for first and last are always 0, skip them
                {
                    //若步长小于允许误差，停止计算
                    if (math.abs(angleAdd) < MaxAcceptableEdgeAngleDifference)
                        break;
                    //单射线检测
                    RayCast(currentAngle, ref currentRay);
                    //检查本次是否出界
                    FogMath2D.CheckEdgeMismatch(
                        in segment.Point,
                        in segment.Direction,
                        in edgeNormal,
                        segment.Radius,
                        segment.Angle,
                        segment.DidHit,
                        currentAngle,
                        in currentRay.point,
                        in currentRay.normal,
                        currentRay.hit,
                        cosDouble,
                        edgeDstThresholdSq,
                        out bool mismatch,//输出是否超出边缘
                        out float2 nextPoint
                    );

#if UNITY_EDITOR
                    //if (DebugMode && i == DEBUGEDGESLICE)
                    //if (DebugMode && DrawEdgeResolveRays)
                    //{
                    //    if (SegmentTest != -1 && SegmentTest == i)
                    //    {
                    //        Debug.DrawLine(Get3Dfrom2D(segment.Point), Get3Dfrom2D(nextPoint) + new float3(0, 1, 0) * .05f, UnityEngine.Random.ColorHSV());
                    //        Debug.DrawRay(EyePosition, DirFromAngle(currentAngle) * currentRay.distance, angleAdd >= 0 ? Color.green : Color.cyan);
                    //    }
                    //}
#endif

                    float sign = mismatch ? -1f : 1f;
                    //若没有超出边缘
                    if (!mismatch)
                    {
                        sign = 1;
                        //将射线改为这个更靠近边缘的射线
                        segment.Direction = currentRay.direction;
                        segment.Angle = currentAngle;
                        segment.Radius = currentRay.distance;
                        EdgeNormals[i] = currentRay.normal;
                        segment.Point = currentRay.point;
                    }
                    //步长减半
                    angleAdd *= 0.5f;
                    currentAngle += angleAdd * sign;
                }
            }
        }

        //此方法只用来画射线
        protected abstract float3 _Get3DPositionfrom2D(float2 twoD);
        float3 Get3Dfrom2D(float2 twoD)
        {
            return _Get3DPositionfrom2D(twoD);
        }
    }
}
