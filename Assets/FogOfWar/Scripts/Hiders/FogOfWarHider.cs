using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;

namespace FOW
{
    //负责跟踪哪些Hider被当前Revealer看到
    public class HiderRevealer
    {
        //被看到的Hider
        public List<FogOfWarHider> HidersSeen = new List<FogOfWarHider>(capacity: 64);
        //用来缓存已发现的Hider，快速查找
        private BitArray seenBits = new BitArray(1024); //cache the already seen hiders using a fast lookup
        //Hider失活时用来向Revealer发送通知，event只有当前类能触发，明确是事件(如 状态改变 按钮点击)
        //Action无返回值，接收一个FogOfWarHider
        public event Action<FogOfWarHider> OnHiderDeactivated;  //used to send notifications to the revealer for OnHiderVisibilityChanged
        //构造函数初始化委托为null
        public HiderRevealer()
        {
            OnHiderDeactivated = null;
        }
        //若发现状态改变若可见Hider加入this，不可见移除this；返回true，否则false
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ProcessSeen(FogOfWarHider hider, bool seen)     //if the seen state changed, return true. otherwise, return false.
        {
            int id = hider.HiderPermanantID;
            //若HiderID超过数组长度，扩容
            if (id >= seenBits.Length)  //resize when needed.
                seenBits.Length = Mathf.NextPowerOfTwo(id + 1);
            //获取之前的可见状态
            bool wasSeen = seenBits[id];
            //状态未改变直接返回
            if (wasSeen == seen)
                return false;
            //将可见状态改为当前状态
            seenBits[id] = seen;
            //若可见，可见Hider加入this
            if (seen)
            {
                HidersSeen.Add(hider);
                hider.AddObserver(this);
            }
            else//反之，移除this
            {
                RemoveSwapBack(hider);
                hider.RemoveObserver(this);
            }
            return true;
        }
        //保存RevealerID，实现O（1）移除
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RemoveSwapBack(FogOfWarHider hider)    //todo: store "revealer id" as dictionary on hider, to make removal o(1)
        {
            //查找Hider的索引
            int idx = HidersSeen.IndexOf(hider);
            if (idx < 0) return;
            //将最后一个元素移到此索引，删除最后一个元素
            int last = HidersSeen.Count - 1;
            HidersSeen[idx] = HidersSeen[last];
            HidersSeen.RemoveAt(last);
        }
        //处理Hider失活
        public void HiderDeactivated(FogOfWarHider hider)
        {
            //从可见列表移除
            RemoveSwapBack(hider);
            //更新位数组为不可见
            seenBits[hider.HiderPermanantID] = false;
            //触发失活时间通知
            OnHiderDeactivated?.Invoke(hider);
        }
        //清空揭露Hider列表
        public void ClearRevealedList()
        {
            foreach (FogOfWarHider hider in HidersSeen)
            {
                if (hider != null)
                {
                    //取消所有观察者注册
                    hider.RemoveObserver(this);
                    seenBits[hider.HiderPermanantID] = false;
                }
            }
            HidersSeen.Clear();
        }
    }
    public class FogOfWarHider : MonoBehaviour
    {
        [FormerlySerializedAs("samplePoints")]
        public Transform[] SamplePoints;//若没有采样点则将Hider的transform作为采样点

        public bool PermanentlyReveal = false;//若true，则Hider会被永久发现
        //采样点间最大距离
        private float maxSamplePointLocalPosition;
        public float MaxSamplePointLocalPosition => maxSamplePointLocalPosition;
        //观察者数量，多少Revealer在观察此Hider
        private int numObservers;
        public int NumObservers => numObservers;
        //观察者列表
        private List<HiderRevealer>observers = new List<HiderRevealer>(capacity:64);
        public List<HiderRevealer> CurrentObservers => observers;
        //缓存Transform
        private Transform cachedTransform;
        public Transform CachedTransform => cachedTransform;
        //缓存2D位置，空间哈希计算减少3D转2D开销
        private float2 cachedPosition;
        public float2 CachedPosition => cachedPosition;
        //是否在FOWW中注册
        private bool IsRegistered;
        //在FOWW中Active的索引
        [NonSerialized]
        public int HiderArrayPosition;     //this hiders index in FogOfWarWorld.ActiveHiders. it can change as hiders are added/removed
        //在FOWW中Unsorted索引
        [NonSerialized]
        public int HiderPermanantID;     //this hiders index in FogOfWarWorld.UnsortedHiders. this will not change as long as the revealer is alive.
        //TODO:空间加速桶
        //[NonSerialized] public List<int> SpatialHashBuckets = new List<int>(capacity: 16);
        //[NonSerialized] public int2 MinBucket = new int2(int.MinValue, int.MinValue);
        //[NonSerialized] public int2 MaxBucket = new int2(int.MinValue, int.MinValue);

        private void OnEnable()
        {
            CalculateSamplePointData();
            RegisterHider();
        }
        private void OnDisable()
        {
            SetActive(true);
            DeregisterHider();
        }
        //计算采样点相关数据
        void CalculateSamplePointData()
        {
            if (SamplePoints.Length == 0)
            {
                SamplePoints = new Transform[1];
                SamplePoints[0] = this.transform;
            }
            maxSamplePointLocalPosition = 0;
            //计算最大采样点间距离
            for (int i = 1; i < SamplePoints.Length; i++)
            {
                float dst = Vector3.Distance(SamplePoints[0].transform.position, SamplePoints[i].transform.position);
                maxSamplePointLocalPosition = math.max(maxSamplePointLocalPosition, dst);
            }
        }
        public void RegisterHider()
        {
            //若FOWW未实例化，加入待注册列表，同Revealer
            if (FogOfWarWorld.instance == null)
            {
                if (!FogOfWarWorld.HidersToRegister.Contains(this))
                {
                    FogOfWarWorld.HidersToRegister.Add(this);
                }
                return;
            }
            //防重复注册
            if (IsRegistered)
            {
                Debug.Log("Tried to double register hider");
                return;
            }

            //MinBucket = new int2(int.MinValue, int.MinValue);
            //MaxBucket = new int2(int.MinValue, int.MinValue);

            IsRegistered = true;
            cachedTransform = transform;//缓存transform
            //注册得到永久ID，Unosorted数组位置
            HiderPermanantID = FogOfWarWorld.instance.RegisterHider(this);
            //设为未激活状态，初始隐藏
            SetActive(false);
        }
        //注销
        public void DeregisterHider()
        {
            //若FOWW未初始化，从待注册列表移除
            if (FogOfWarWorld.instance == null)
            {
                if (FogOfWarWorld.HidersToRegister.Contains(this))
                {
                    FogOfWarWorld.HidersToRegister.Remove(this);
                }
                return;
            }
            if (!IsRegistered)
            {
                //Debug.Log("Tried to de-register hider thats not registered");
                return;
            }

            IsRegistered = false;
            FogOfWarWorld.instance.DeRegisterHider(this);//FOWW中注销
            //通知所有Revealer，thisHider已经失活
            foreach (HiderRevealer revealer in CurrentObservers)
            {
                revealer.HiderDeactivated(this);
            }
            //重置Revealer数，Revealer列表
            numObservers = 0;
            CurrentObservers.Clear();
            //SparseRevealerGrid.RemoveHider(this);//空间哈希移除
        }

        //增加Revealer
        public void AddObserver(HiderRevealer Observer)
        {
            CurrentObservers.Add(Observer);
            if (PermanentlyReveal)
            {
                //让此脚本除部分生命周期以外的都停止
                enabled = false;
                return;
            }
            //若第一个Revealer，设为显示
            if (NumObservers == 0)
            {
                SetActive(true);
            }
            numObservers++;
        }
        //移除Revealer
        public void RemoveObserver(HiderRevealer Observer)
        {
            CurrentObservers.Remove(Observer);
            numObservers--;
            //若没有Revealer，设为隐藏
            if (NumObservers == 0)
            {
                SetActive(false);
            }
        }

        public delegate void OnChangeActive(bool isActive);
        public event OnChangeActive OnActiveChanged;
        //设为活跃并触发事件
        void SetActive(bool isActive)
        {
            OnActiveChanged?.Invoke(isActive);
        }

        //TODO:更新空间哈希桶
    }
}
