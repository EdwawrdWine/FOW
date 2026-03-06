using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using Unity.Mathematics;
using UnityEngine;

namespace FOW
{
    public class FogOfWarRevealer3D : RaycastRevealer
    {
        public static PlaneProjection Projection;
        public readonly struct PlaneProjection
        {
            public readonly int Axis0;
            public readonly int Axis1;
            public readonly int HeightAxis;

            public readonly float3 UpVector;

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
            //3D坐标v投影到游戏平面
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float2 Project(float3 v)
            {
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

        public override float3 GetEyePosition()
        {
            float3 eyePos = (float3)CachedTransform.position + FogOfWarWorld.UpVector * EyeOffset;//此处EyeOffset暂设为0，写不写无所谓
            //TODO:启用迷雾像素化 && 四舍五入Revealer位置:适配低分辨率纹理
            
            return eyePos;
        }

        // 【内联优化】获取探雾者眼睛的旋转角度（朝向）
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
            ForwardVectorCached = Projection.HeightAxis == 1?CachedTransform.forward : CachedTransform.up;
            ForwardVectorProjectedCached = math.normalize(Projection.Project(ForwardVectorCached));
        }
    }
}
