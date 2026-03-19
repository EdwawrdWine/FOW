using System.Collections;
using System.Collections.Generic;
using UnityEngine;

//实现HiderSetActive的行为，用于隐藏整个对象包括碰撞体等
namespace FOW
{
    public class HiderDisableObjects : HiderBehavior
    {
        //要隐藏的对象数组
        [SerializeField] private GameObject[] ObjectsToHide;
        //遍历数组隐藏/显示所有
        protected override void OnHide()
        {
            foreach (GameObject o in ObjectsToHide)
                o.SetActive(false);
        }
        protected override void OnReveal()
        {
            foreach (GameObject o in ObjectsToHide)
                o.SetActive(true);
        }
        //public方法，动态修改待隐藏对象数组
        public void ModifyHiddenObjects(GameObject[] newObjectsToHide)
        {
            //先执行显示逻辑，防止新对象赋值后为隐藏
            OnReveal();
            ObjectsToHide = newObjectsToHide;
            //若脚本本身未启用，返回
            if (!enabled)
                return;
            //根据当前状态更新显示/隐藏状态
            if (!IsEnabled)
                OnHide();
            else
                OnReveal();
        }
    }
}
