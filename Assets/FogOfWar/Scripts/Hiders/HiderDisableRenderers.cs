using System.Collections;
using System.Collections.Generic;
using FOW;
using UnityEngine;
//实现Renderer.enable具体行为
namespace FOW
{
    public class HiderDisableRenderers : HiderBehavior
    {
        //待办Renderer数组
        [SerializeField] private Renderer[] ObjectsToHide;
        //只隐藏/显示Renderer，只改变画面，对象本身激活
        protected override void OnHide()
        {
            foreach (Renderer renderer in ObjectsToHide)
                renderer.enabled = false;
        }

        protected override void OnReveal()
        {
            foreach (Renderer renderer in ObjectsToHide)
                renderer.enabled = true;
        }
        //同Objects脚本，手动，防止隐藏者物件未隐藏
        public void ModifyHiddenRenderers(Renderer[] newObjectsToHide)
        {
            OnReveal();
            ObjectsToHide = newObjectsToHide;
            if (!enabled)
                return;

            if (!IsEnabled)
                OnHide();
            else
                OnReveal();
        }
    }
}
