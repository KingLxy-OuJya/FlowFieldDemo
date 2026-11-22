using UnityEngine;
using UnityEngine.InputSystem;

//2.5D RTS相机:焦点在地面,相机按俯角/水平角拉开一段距离
[RequireComponent(typeof(Camera))]
public sealed class NewRtsCamera : MonoBehaviour
{
    //视角
    [Range(20f, 89f)] public float pitch = 62f;
    public float yaw = 45f;
    public bool orthographic = false;

    //距离
    [Min(2f)] public float minDistance = 6f;
    [Min(4f)] public float maxDistance = 70f;
    public float startDistance = 28f;

    //操作
    [Min(0f)] public float panSpeed = 1.2f;
    [Min(0.1f)] public float zoomStep = 3f;
    [Min(0f)] public float rotateSpeed = 90f;
    public bool edgeScroll = false;
    [Min(1f)] public float edgeSize = 12f;

    //范围
    public bool clampToGrid = true;

    //开局把镜头对准场地中心
    public bool centerOnStart = true;

    private Camera cam;
    private Vector3 focus;
    private float distance;
    private Vector2 lastMouse;
    private readonly Plane groundPlane = new Plane(Vector3.up, Vector3.zero);

    private Vector2 minXZ = new Vector2(0f, 0f);
    private Vector2 maxXZ = new Vector2(24f, 24f);

    //当前焦点,供外部使用
    public Vector3 Focus => focus;

    private void Awake()
    {
        cam = GetComponent<Camera>();

        //关掉旧的跟随相机脚本,避免每帧抢位置
        disableLegacyCamera();

        refreshBounds();

        distance = Mathf.Clamp(startDistance, minDistance, maxDistance);

        //焦点放在相机当前正下方的地面
        focus = new Vector3(transform.position.x, 0f, transform.position.z);
        clampFocus();

        applyTransform();
    }

    //等所有Awake跑完,拿到真实网格范围再居中
    private void Start()
    {
        refreshBounds();

        if (centerOnStart)
            focus = new Vector3((minXZ.x + maxXZ.x) * 0.5f, 0f, (minXZ.y + maxXZ.y) * 0.5f);

        clampFocus();
        applyTransform();
    }

    //关掉任何叫Camera01的旧脚本
    private void disableLegacyCamera()
    {
        MonoBehaviour[] all = GetComponents<MonoBehaviour>();

        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null || all[i] == this) continue;
            if (all[i].GetType().Name != "Camera01") continue;

            all[i].enabled = false;
        }
    }

    //从CrowdSim拿网格范围
    private void refreshBounds()
    {
        if (!clampToGrid) return;

        NewCrowdSim sim = FindFirstObjectByType<NewCrowdSim>();
        if (sim == null || sim.field == null) return;

        float size = Mathf.Max(sim.field.width, sim.field.height) * sim.field.cellDiameter;

        minXZ = sim.field.originPos;
        maxXZ = sim.field.originPos + new Vector2(size, size);
    }

    //把镜头对准某个世界点
    public void focusOn(Vector3 world)
    {
        focus = new Vector3(world.x, 0f, world.z);
        clampFocus();
        applyTransform();
    }

    //把焦点夹在网格内
    private void clampFocus()
    {
        focus.y = 0f;
        if (!clampToGrid) return;

        focus.x = Mathf.Clamp(focus.x, minXZ.x, maxXZ.x);
        focus.z = Mathf.Clamp(focus.z, minXZ.y, maxXZ.y);
    }

    //按俯角/水平角/距离摆好相机
    private void applyTransform()
    {
        cam.orthographic = orthographic;

        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 offset = rot * new Vector3(0f, 0f, -distance);

        transform.position = focus + offset;
        transform.rotation = Quaternion.LookRotation(focus - transform.position, Vector3.up);

        if (orthographic) cam.orthographicSize = Mathf.Max(1f, distance * 0.55f);
    }

    private void Update()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

        //Q/E旋转水平角
        if (Keyboard.current != null && rotateSpeed > 0f)
        {
            float rot = 0f;
            if (Keyboard.current.qKey.isPressed) rot += 1f;
            if (Keyboard.current.eKey.isPressed) rot -= 1f;

            if (rot != 0f)
            {
                yaw += rot * rotateSpeed * dt;
                applyTransform();
            }
        }

        //滚轮缩放,锚定鼠标下的地面点
        if (Mouse.current != null)
        {
            float scroll = Mouse.current.scroll.ReadValue().y;

            if (Mathf.Abs(scroll) > 0.01f)
            {
                float notches = Mathf.Clamp(scroll / 120f, -3f, 3f);
                float target = Mathf.Clamp(distance - notches * zoomStep, minDistance, maxDistance);

                if (!Mathf.Approximately(target, distance))
                {
                    Vector2 mouse = Mouse.current.position.ReadValue();
                    bool hasBefore = tryGroundPoint(mouse, out Vector3 before);

                    distance = target;
                    applyTransform();

                    if (hasBefore && tryGroundPoint(mouse, out Vector3 after))
                    {
                        focus.x += before.x - after.x;
                        focus.z += before.z - after.z;
                        applyTransform();
                    }
                }
            }
        }

        //地面上的屏幕右和屏幕上
        Vector3 right = transform.right;
        right.y = 0f;
        right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;

        Vector3 up = transform.up;
        up.y = 0f;
        up = up.sqrMagnitude > 1e-6f ? up.normalized : Vector3.forward;

        Vector3 wish = Vector3.zero;

        //键盘平移
        if (Keyboard.current != null)
        {
            float h = 0f;
            float v = 0f;
            Keyboard k = Keyboard.current;

            if (k.wKey.isPressed || k.upArrowKey.isPressed) v += 1f;
            if (k.sKey.isPressed || k.downArrowKey.isPressed) v -= 1f;
            if (k.dKey.isPressed || k.rightArrowKey.isPressed) h += 1f;
            if (k.aKey.isPressed || k.leftArrowKey.isPressed) h -= 1f;

            if (h != 0f || v != 0f)
                wish += (right * h + up * v).normalized * (panSpeed * distance * dt);
        }

        //中键拖拽,内容跟着鼠标走
        if (Mouse.current != null)
        {
            if (Mouse.current.middleButton.wasPressedThisFrame)
                lastMouse = Mouse.current.position.ReadValue();

            if (Mouse.current.middleButton.isPressed)
            {
                Vector2 cur = Mouse.current.position.ReadValue();
                Vector2 delta = cur - lastMouse;
                lastMouse = cur;

                float worldPerPixel = orthographic
                    ? 2f * Mathf.Max(1f, distance * 0.55f) / Mathf.Max(1, Screen.height)
                    : 2f * distance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) /
                      Mathf.Max(1, Screen.height);

                wish += (-right * delta.x - up * delta.y) * worldPerPixel;
            }
        }

        //边缘滚动
        if (edgeScroll && Application.isFocused && Mouse.current != null)
        {
            Vector2 m = Mouse.current.position.ReadValue();

            float ex = 0f;
            float ey = 0f;

            if (m.x < edgeSize) ex = -1f;
            else if (m.x > Screen.width - edgeSize) ex = 1f;

            if (m.y < edgeSize) ey = -1f;
            else if (m.y > Screen.height - edgeSize) ey = 1f;

            if (ex != 0f || ey != 0f)
                wish += (right * ex + up * ey) * (panSpeed * distance * dt);
        }

        //应用平移
        if (wish.sqrMagnitude > 0f)
        {
            focus += wish;
            clampFocus();
            applyTransform();
        }
    }

    //屏幕点投到地面
    private bool tryGroundPoint(Vector2 screen, out Vector3 world)
    {
        world = default;

        Ray ray = cam.ScreenPointToRay(screen);
        if (!groundPlane.Raycast(ray, out float enter)) return false;

        world = ray.GetPoint(enter);
        return true;
    }

    private void OnValidate()
    {
        if (maxDistance < minDistance) maxDistance = minDistance;
        startDistance = Mathf.Clamp(startDistance, minDistance, maxDistance);
    }
}
