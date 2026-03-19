using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

///重要数据结构
///NativeArray Unity高性能数组，JobSystem用，渲染用
///IJobFor 能被JobSystem并行执行的任务结构体，必须实现Execute(int i)方法，对每个索引执行一次
///JobHandle 句柄job.ScheduleParallel返回JobHandle，知道任务是否完成，等待任务完成，将多个任务串成依赖
namespace FOW
{
    //此类实为工具类
    public class FogOfWarRevealer3D : RaycastRevealer
    {
        //public int rev3dProp;
        private NativeArray<RaycastCommand> RaycastCommandsNative;//批量射线检测命令
        private NativeArray<RaycastHit> RaycastHits;//射线检测结果
        //private NativeArray<float3> Vector3Directions;
        //Job相关句柄
        private JobHandle IterationOneRaycastJobHandle;
        private Phase1SetupJob SetupJob;
        private JobHandle SetupJobJobHandle;
        private GetVector2Data Vector2DataJob;//并行结构体，计算保存所有射线数据
        private JobHandle Vector2NormalJobHandle;
        private PhysicsScene physicsScene;//物理场景(独立物理世界，避免全局物理冲突)

        public static PlaneProjection Projection;//投影方法结构体实例
#if UNITY_2022_2_OR_NEWER
        public QueryParameters RayQueryParameters;//射线查询参数
#endif
        public readonly struct PlaneProjection
        {
            public readonly int Axis0;
            public readonly int Axis1;
            public readonly int HeightAxis;

            public readonly float3 UpVector;

            //构造函数，设游戏平面和上方向
            public PlaneProjection(FogOfWarWorld.GamePlane plane)
            {
                switch (plane)
                {
                    case FogOfWarWorld.GamePlane.XZ:
                        Axis0 = 0; Axis1 = 2; HeightAxis = 1;
                        UpVector = new float3(0, 1, 0);
                        break;
                    case FogOfWarWorld.GamePlane.XY:
                        Axis0 = 0; Axis1 = 1; HeightAxis = 2;
                        UpVector = new float3(0, 0, 1);
                        break;
                    default://YZ
                        Axis0 = 2; Axis1 = 1; HeightAxis = 0;
                        UpVector = new float3(1, 0, 0);
                        break;
                }
            }

            //内联，加快速度
            //3D坐标v投影到游戏平面，得到投影坐标
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float2 Project(float3 v)
            {
                //例，XZ平面Axis0=0，Axis1=2，得到的就是x和z分量
                return new float2(v[Axis0], v[Axis1]);
            }
            //获取坐标高度值
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float GetHeight(float3 v)
            {
                return v[HeightAxis];
            }
            //用投影坐标加高度，还原3D坐标
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float3 To3D(float2 v, float height)
            {
                float3 result = default;
                result[Axis0] = v.x;
                result[Axis1] = v.y;
                result[HeightAxis] = height;
                return result;
            }
            //根据角度生成对应平面上的方向向量
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float3 DirectionFromAngle(float angleDeg)
            {
                float s, c;
                math.sincos(math.radians(angleDeg), out s, out c);
                float3 dir = default;
                dir[Axis0] = c;//x
                dir[Axis1] = s;//z
                dir[HeightAxis] = 0;
                return dir;
            }
            //计算两3D坐标在2D的距离(平方)
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float DistanceSq2D(float3 a, float3 b)
            {
                float dx = a[Axis0] - b[Axis0];
                float dy = a[Axis1] - b[Axis1];
                return dx * dx + dy * dy;
            }
            //计算两3D坐标在2D的距离(开方)
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float Distance2D(float3 a, float3 b)
            {
                float dx = a[Axis0] - b[Axis0];
                float dy = a[Axis1] - b[Axis1];
                return math.sqrt(dx * dx + dy * dy);
            }
            //计算两3D坐标高度差绝对值
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float HeightDifference(float3 a, float3 b)
            {
                return math.abs(a[HeightAxis] - b[HeightAxis]);
            }
            //设置Height
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float3 SetHeight(float3 v, float newHeight)
            {
                float3 result = v;
                result[HeightAxis] = newHeight;
                return result;
            }
            //得到物体绕Height的欧拉角
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float GetRotationAngle(quaternion rot)
            {
                float3 euler = math.degrees(ToEuler(rot));
                return euler[HeightAxis];
            }
            //私有辅助，四元数转换成欧拉角
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float3 ToEuler(quaternion q)
            {
                float3 euler;

                // Roll (x)
                float sinr_cosp = 2f * (q.value.w * q.value.x + q.value.y * q.value.z);
                float cosr_cosp = 1f - 2f * (q.value.x * q.value.x + q.value.y * q.value.y);
                euler.x = math.atan2(sinr_cosp, cosr_cosp);

                // Pitch (y)
                float sinp = 2f * (q.value.w * q.value.y - q.value.z * q.value.x);
                euler.y = math.abs(sinp) >= 1f ? math.sign(sinp) * math.PI / 2f : math.asin(sinp);

                // Yaw (z)
                float siny_cosp = 2f * (q.value.w * q.value.z + q.value.x * q.value.y);
                float cosy_cosp = 1f - 2f * (q.value.y * q.value.y + q.value.z * q.value.z);
                euler.z = math.atan2(siny_cosp, cosy_cosp);

                return euler;
            }
        }

        #region 数据结构
        //IJobFor:并行遍历索引。根据角度生成射线方向->填充RaycastCommand
        [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low, OptimizeFor = OptimizeFor.Performance)]
        struct Phase1SetupJob : IJobFor
        {
            public PlaneProjection Proj;// 平面投影工具

            public float FirstAngle;
            public float AngleStep;
            public float RayDistance;
            public float3 EyePosition;

#if UNITY_2022_2_OR_NEWER
            public QueryParameters Parameters;
#endif
            public int LayerMask;

#if UNITY_2021_2_OR_NEWER
            public PhysicsScene PhysicsScene;
#endif
            //无别名，消除冗余读写，提升性能
            [WriteOnly, NoAlias] public NativeArray<float> RayAngles;
            [WriteOnly, NoAlias] public NativeArray<float2> Vector2Directions;
            [WriteOnly, NoAlias] public NativeArray<RaycastCommand> RaycastCommandsNative;

            public void Execute(int id)
            {
                // 计算当前射线的角度（math.mad：高性能乘加运算，替代a*b+c）
                //float angle = FirstAngle + (AngleStep * id);
                float angle = math.mad(AngleStep, id, FirstAngle);
                RayAngles[id] = angle;
                // 角度 → 3D方向向量
                float3 dir = Proj.DirectionFromAngle(angle);
                // 3D方向向量 → 2D投影方向
                Vector2Directions[id] = Proj.Project(dir);

#if UNITY_2022_2_OR_NEWER
                //参数：物理场景，射线起点，射线方向，新版遮挡物属性打包，射线最大长度
                RaycastCommandsNative[id] = new RaycastCommand(PhysicsScene, EyePosition, dir, Parameters, RayDistance);
#else
                RaycastCommandsNative[id] = new RaycastCommand(EyePosition, dir, RayDistance, layerMask: LayerMask);
#endif
                //RaycastCommandsNative[id] = new RaycastCommand(PhysicsScene, EyePosition, dir, RayDistance, layerMask: LayerMask, maxHits: 1);
                //RaycastCommandsNative[id] = new RaycastCommand(EyePosition, dir, RayDistance, layerMask: LayerMask);
            }
        }
        //多线程计算射线数据
        [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low, OptimizeFor = OptimizeFor.Performance)]
        struct GetVector2Data : IJobFor
        {
            public PlaneProjection Proj;
            public float RayDistance;//射线最大距离
            public float2 ProjectedEyePosition;
            [ReadOnly] public NativeArray<RaycastHit> RaycastHits;//输入：射线检测结果
            [ReadOnly] public NativeArray<float2> RayDirections;//输入：射线2D方向

            [WriteOnly, NoAlias] public NativeArray<bool> Hits;//输出：是否碰撞
            [WriteOnly, NoAlias] public NativeArray<float> Distance;//输出：射线实际命中距离
            [WriteOnly, NoAlias] public NativeArray<float2> OutPoints;//输出：射线终点2D坐标
            [WriteOnly, NoAlias] public NativeArray<float2> OutNormals;//输出：命中法线2D向量
            public void Execute(int id)
            {
                float hitDist = RaycastHits[id].distance;//从起点到碰撞点的距离
                bool hit = hitDist > 0f;//若未碰撞则距离为0

                float dist = math.select(RayDistance, hitDist, hit);//是否hit判断射线距离
                float2 dir = RayDirections[id];//方向
                float2 point = ProjectedEyePosition + dir * dist;//终点坐标

                float2 projectionNormal = math.normalizesafe(Proj.Project(RaycastHits[id].normal));//得到归一化游戏平面（XZ）法线
                float2 hitNormal = math.select(-dir, projectionNormal, hit);//未击中时以反方向为法线，否则为击中面法线

                //填数据
                Hits[id] = hit;
                Distance[id] = dist;
                OutPoints[id] = point;
                OutNormals[id] = hitNormal;
            }
        }
        #endregion


        #region Raycast使用
        // 初始化探雾者：创建原生数组、初始化Job、绑定物理场景
        protected override void _InitRevealer(int StepCount)
        {
            physicsScene = gameObject.scene.GetPhysicsScene();//取得当前物理场景

            RaycastCommandsNative = new NativeArray<RaycastCommand>(StepCount, Allocator.Persistent);
            RaycastHits = new NativeArray<RaycastHit>(StepCount, Allocator.Persistent);

#if UNITY_2022_2_OR_NEWER
            RayQueryParameters = new QueryParameters(ObstacleMask, false, QueryTriggerInteraction.UseGlobal, false);
#endif
            // 初始化Phase1SetupJob：批量生成射线检测命令
            SetupJob = new Phase1SetupJob()
            {
                Proj = Projection,
                RayAngles = FirstIteration.RayAngles,
                Vector2Directions = FirstIteration.Directions,
                RaycastCommandsNative = RaycastCommandsNative,//引用了外面的Native，这是Native的特性

            };
            // 初始化GetVector2DataJob：处理射线检测结果，转换为2D数据
            Vector2DataJob = new GetVector2Data()
            {
                Proj = Projection,
                RaycastHits = RaycastHits,//同上Native
                Hits = FirstIteration.Hits,
                Distance = FirstIteration.Distances,
                RayDirections = FirstIteration.Directions,
                OutPoints = FirstIteration.Points,
                OutNormals = FirstIteration.Normals
            };
        }
        // 清理资源：释放原生数组（必须手动释放，避免内存泄漏）
        protected override void _CleanupRaycastRevealer()
        {
            //if (!RaycastCommandsNative.IsCreated)
            //	return;

            if (RaycastCommandsNative.IsCreated)
                RaycastCommandsNative.Dispose();
            if (RaycastHits.IsCreated)
                RaycastHits.Dispose();
            //Vector3Directions.Dispose();
        }

        // 第一阶段迭代：批量生成射线命令 → 执行射线检测 → 处理检测结果
        // firstAngle：视野起始角度，angleStep：射线角度步长（步长越小，视野越精细）
        protected override void IterationOne(float firstAngle, float angleStep)
        {
            SetupJob.FirstAngle = firstAngle;
            SetupJob.AngleStep = angleStep;
            SetupJob.RayDistance = TotalRevealerRadius;//Revealer视野总半径，在父类
            SetupJob.EyePosition = EyePosition;//Revealer眼睛位置，带高度偏移，父类中
#if UNITY_2022_2_OR_NEWER
			RayQueryParameters.layerMask = ObstacleMask;
			SetupJob.Parameters = RayQueryParameters;
#else
            SetupJob.LayerMask = ObstacleMask;// 遮挡物图层
#endif
            //并行计算射线方向和击中信息RaycastHit
            SetupJobJobHandle = SetupJob.ScheduleParallel(FirstIterationStepCount, CommandsPerJob, default(JobHandle));
            //TODO:编辑器模式下绘制射线

            //将结果写入Vector2Data的RaycastHits
            //所有射线参数，结果，每个Job最少多少射线，依赖Job
            IterationOneRaycastJobHandle = RaycastCommand.ScheduleBatch(RaycastCommandsNative, RaycastHits, 90, SetupJobJobHandle);

            Vector2DataJob.RayDistance = TotalRevealerRadius;
            Vector2DataJob.ProjectedEyePosition = Projection.Project(EyePosition);
            // 调度GetVector2DataJob：处理射线检测结果，转换为2D数据（依赖射线检测完成）
            Vector2NormalJobHandle = Vector2DataJob.ScheduleParallel(FirstIterationStepCount, CommandsPerJob, IterationOneRaycastJobHandle);
            
            PreReqJobHandle = Vector2NormalJobHandle;
        }
        //非批量检测射线
        RaycastHit RayHit;//单射线检测
        protected override void RayCast(float angle, ref SightRay ray)
        {
            float3 direction = DirFromAngle(angle);//角度得到3D方向
            ray.angle = angle;
            ray.direction = GetVector2D(direction);//3D方向转2D方向
            // 执行物理射线检测，结果输出给RayHit
            if (physicsScene.Raycast(EyePosition, direction, out RayHit, TotalRevealerRadius, ObstacleMask))
            {
                ray.hit = true;
                ray.normal = math.normalizesafe(GetVector2D(RayHit.normal));// 命中法线2D化
                ray.distance = RayHit.distance;
                ray.point = GetVector2D(RayHit.point);// 碰撞点2D化
            }
            else
            {
                ray.hit = false;
                ray.normal = -ray.direction;// 未命中则法线为反方向
                ray.distance = TotalRevealerRadius;
                //ray.point = GetVector2D(CachedTransform.position) + (ray.direction * RayDistance);
                ray.point = GetVector2D(EyePosition) + ray.direction * TotalRevealerRadius;
            }
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        #endregion

        #region 工具类
        //父类使用，获取眼睛位置
        public override float3 GetEyePosition()
        {
            float3 eyePos = (float3)CachedTransform.position + FogOfWarWorld.UpVector * EyeOffset;//此处EyeOffset暂设为0，写不写无所谓
                                                                                                  //TODO:启用迷雾像素化 && 四舍五入Revealer位置:适配低分辨率纹理

            return eyePos;
        }

        // 【内联优化】获取探雾者眼睛的旋转角度（朝向）上下？
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override float GetEyeRotation()
        {
            //float2 forward2D = Projection.Project(GetForward());
            return math.degrees(math.atan2(ForwardVectorProjectedCached.x, ForwardVectorProjectedCached.y));
        }

        protected override void SetPositionAndHeight()
        {
            RevealerPosition = Projection.Project(EyePosition);//通过EyePos得到位置
            RevealerHeightPosition = Projection.GetHeight(EyePosition);//同理得到高度
        }

        //设置缓存前方向向量
        protected override void SetCachedForward()
        {
            ForwardVectorCached = Projection.HeightAxis == 1 ? CachedTransform.forward : CachedTransform.up;
            ForwardVectorProjectedCached = math.normalize(Projection.Project(ForwardVectorCached));//投影
        }


        // 【内联优化】角度→3D方向向量（封装Projection，简化调用）
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override float3 DirFromAngle(float angleInDegrees)
        {
            return Projection.DirectionFromAngle(angleInDegrees);
        }
        // 【内联优化】3D向量 → 2D投影（封装Projection.Project，简化调用）
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float2 GetVector2D(float3 v)
        {
            return Projection.Project(v);
        }
        // 2D坐标→3D坐标（抽象方法实现）
        protected override float3 _Get3DPositionfrom2D(float2 pos)
        {
            return Projection.To3D(pos, Projection.GetHeight(CachedTransform.position));
        }

        //=================================================================================
        //=================================================================================
        //TODO：测评
        // 核心判断：探雾者是否能看到指定Hider（被探测目标）
        // 逻辑：距离过滤 → 高度差过滤 → 采样点可见性判断
        //[MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override bool CanSeeHider(FogOfWarHider hiderInQuestion, float2 hiderPosition)
        {
            float maxSampleDist = hiderInQuestion.MaxSamplePointLocalPosition;// Hider最大采样点偏移
            float distSqToHider = FogMath2D.DistanceSq(hiderPosition, RevealerPosition);// 2D距离平方

            // 快速路径：Hider只有1个采样点 → 直接判断距离
            if (maxSampleDist == 0)     //fast path for hiders with 1 sample point
            {
                //距离超出可视距离
                if (distSqToHider > hiderSightDistSq)
                    return false;
            }
            else
            {
                // Expand search radius by max sample offset so we don't miss hiders 
                // whose origin is outside range but sample points are inside
                // 扩展检测半径（避免Hider原点在视野外，但采样点在视野内）
                // 阈值改为可视距离加采样点间最大距离
                float threshold = hiderSightDist + maxSampleDist;
                if (distSqToHider > threshold * threshold)
                    return false;
            }

            //return false;
            // 高度差过滤：高度差超过阈值则不可见（如高台遮挡）
            float heightDist = Projection.HeightDifference(EyePosition, hiderInQuestion.SamplePoints[0].position) - maxSampleDist;

            if (heightDist > hiderHeightSightDist)
                return false;

            // 快速路径：Hider只有1个采样点 → 直接判断可见性
            if (maxSampleDist == 0)   //if only one sample point, then skip loop and extra distance calcs
                return CanSeeWorldPositionPartTwo(distSqToHider, hiderInQuestion.SamplePoints[0].position);

            // 遍历所有采样点：只要有一个采样点可见，Hider就可见
            for (int j = 0; j < hiderInQuestion.SamplePoints.Length; j++)
            {
                if (CanSeeHiderExtraSamplePoint(hiderInQuestion.SamplePoints[j]))
                    return true;
            }

            return false;
        }
        // 判断Hider额外采样点是否可见
        bool CanSeeHiderExtraSamplePoint(Transform samplePoint)
        {
            return CanSeeWorldPosition(samplePoint.position);
        }
        // 判断指定3D位置，采样点是否可见（距离 + 高度 + 遮挡检测）
        bool CanSeeWorldPosition(float3 samplePointPosition)
        {
            // 高度差过滤
            float heightDist = Projection.HeightDifference(EyePosition, samplePointPosition);
            if (heightDist > hiderHeightSightDist)
                return false;
            // 2D距离平方过滤
            float sqDistToPoint = Projection.DistanceSq2D(samplePointPosition, EyePosition);
            if (sqDistToPoint > hiderSightDistSq)
                return false;
            // 视野扇形 + 遮挡检测
            return CanSeeWorldPositionPartTwo(sqDistToPoint, samplePointPosition);
        }
        float3 hiderPosition;
        float3 revealerOrigin;
        //part 2 handles vision angle + occlusion
        // 第二阶段可见性判断：视野扇形 + 遮挡检测（核心逻辑）
        bool CanSeeWorldPositionPartTwo(float sqDistToPoint, float3 samplePointPosition)
        {
            // 无遮挡半径内：直接可见（如探雾者周围一定范围无视遮挡）
            if (sqDistToPoint < unobscuredHiderSightDistSq)
                return unobscuredRadius >= 0;   //for negative ubobscured radius
            // 判断目标是否在视野扇形内
            if (IsInFOV(samplePointPosition - EyePosition, ForwardVectorProjectedCached))
            {
                // 不启用遮挡检测：直接可见
                if (!useOcclusion)
                    return true;
                // 调整探雾者射线起点高度（适配Hider高度）
                revealerOrigin = EyePosition;
                if (SetHiderRayOriginToHidersHeight)
                    SetRevealerOrigin(EyePosition, samplePointPosition);
                // 调整Hider射线终点高度（适配探雾者高度）
                hiderPosition = samplePointPosition;
                if (SetHiderRayDestinationToRevealersHeight)
                    SetHiderPositionToMyHeight(samplePointPosition, EyePosition);
                //else
                //	hiderPosition = samplePointPosition;
                // 射线检测遮挡：无碰撞则可见
                float distToPoint = math.sqrt(sqDistToPoint);
                //判断射线从起点到终点有无碰撞
                if (!physicsScene.Raycast(revealerOrigin, hiderPosition - revealerOrigin, out RayHit, distToPoint, ObstacleMask))
                {
#if UNITY_EDITOR
                    //if (DrawHiderSamples)
                    //    Debug.DrawLine(revealerOrigin, hiderPosition, Color.green);
#endif
                    return true;
                }
#if UNITY_EDITOR
                //else
                //{
                //    if (DebugLogHiderBlockerName)
                //        Debug.Log(RayHit.collider.gameObject.name);
                //    if (DrawHiderSamples)
                //    {
                //        Debug.DrawLine(revealerOrigin, RayHit.point, Color.green);
                //        Debug.DrawLine(RayHit.point, hiderPosition, Color.red);
                //    }
                //}
#endif
            }

            return false;
        }
        // 【内联优化】判断目标方向是否在视野扇形内
        //方向，物体前方向
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool IsInFOV(float3 dirToTarget, float2 forwardProjected)
        {
            if (CircleIsComplete)
                return true;
            float2 dirProjected = math.normalize(Projection.Project(dirToTarget));// 目标方向2D投影
            // 点积判断：点积≥cos(半视野角) → 在视野内（点积越大，方向越接近）
            return math.dot(dirProjected, forwardProjected) >= cosHalfViewAngle;
        }

        // 【内联优化】将Hider位置的高度设为探雾者高度（用于水平射线检测）
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SetHiderPositionToMyHeight(float3 point, float3 eyePosition)
        {
            hiderPosition = Projection.SetHeight(point, Projection.GetHeight(eyePosition));
        }
        // 【内联优化】将探雾者射线起点高度设为Hider高度（用于水平射线检测）
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SetRevealerOrigin(float3 point, float3 _hiderPosition)
        {
            revealerOrigin = Projection.SetHeight(point, Projection.GetHeight(_hiderPosition));
        }
        #endregion
    }
}
