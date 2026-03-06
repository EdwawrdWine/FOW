using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class PlayerController : MonoBehaviour
{
    public float moveSpeed = 5f;
    public float acceleration = 20;
    private CharacterController cc;
    private bool cursorLocked;

    float finalSpeed;

    Vector2 inputDir = Vector2.zero;
    Vector2 velocityHorizontal = Vector2.zero;
    Vector3 finalVelocity = Vector3.zero;

    private void Awake()
    {
        cc = GetComponent<CharacterController>();
        cursorLocked = true;
        Cursor.lockState = CursorLockMode.Locked;//将鼠标锁定在屏幕中央
        Cursor.visible = false;//隐藏光标
    }
    
    void Update()
    {
        //锁定鼠标逻辑
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            cursorLocked = !cursorLocked;
            if (cursorLocked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            else
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        if (cursorLocked)
        {
            this.transform.Rotate(0, Input.GetAxis("Mouse X"), 0);
            //省略：视角上下，因为暂时不用
        }
        DetectInput();
        Movement();
    }

    public void DetectInput()
    {
        finalSpeed = 0;
        inputDir = Vector2.zero;

        bool[] keyboradInput = new bool[]
        {
            Input.GetKey(KeyCode.W),
            Input.GetKey(KeyCode.S),
            Input.GetKey(KeyCode.A),
            Input.GetKey(KeyCode.D)
        };

        if (keyboradInput[0])
        {
            inputDir.y += 1;
            finalSpeed = moveSpeed;
        }
        if (keyboradInput[1])
        {
            inputDir.y -= 1;
            finalSpeed = moveSpeed;
        }
        if (keyboradInput[2])
        {
            inputDir.x -= 1;
            finalSpeed = moveSpeed;
        }
        if (keyboradInput[3])
        {
            inputDir.x += 1;
            finalSpeed = moveSpeed;
        }
    }

    public void Movement()
    {
        if (cc.isGrounded)
        {
            finalVelocity.y = 0;
        }

        Vector2 forward = new Vector2(this.transform.forward.x, this.transform.forward.z);
        Vector2 right = new Vector2(this.transform.right.x, this.transform.right.z);
        
        //最终实际运动方向
        Vector2 finalDir = Vector3.Normalize(inputDir.x * right + inputDir.y * forward);
        //运动加速度，（初始速度，方向，加速度）
        velocityHorizontal = Vector2.MoveTowards(velocityHorizontal, finalDir.normalized * finalSpeed, Time.deltaTime * acceleration);

        finalVelocity.x = velocityHorizontal.x * Time.deltaTime;
        finalVelocity.z = velocityHorizontal.y * Time.deltaTime;
        finalVelocity.y = -9.8f * Time.deltaTime;

        cc.enabled = true;
        cc.Move(finalVelocity);
        cc.enabled = false;
    }
}
