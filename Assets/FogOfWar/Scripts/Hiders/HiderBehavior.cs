using System.Collections;
using System.Collections.Generic;
using UnityEngine;

//定义显示/隐藏通用规则的父类
namespace FOW
{
    //强制挂载此脚本要有FogOfWarHider组件
    [RequireComponent(typeof(FogOfWarHider))]
    public abstract class HiderBehavior : MonoBehaviour
    {
        protected bool IsEnabled;//保存当前状态
        protected virtual void Awake()
        {
            //初始执行隐藏逻辑
            OnHide();
            //订阅事件：激活状态改变
            GetComponent<FogOfWarHider>().OnActiveChanged += OnStatusChanged;
        }
        //回调方法，响应激活状态改变
        void OnStatusChanged(bool isEnabled)
        {
            IsEnabled = isEnabled;
            //若true揭露，false隐藏
            if (isEnabled)
                OnReveal();
            else
                OnHide();
        }
        protected abstract void OnReveal();
        protected abstract void OnHide();
    }
}
