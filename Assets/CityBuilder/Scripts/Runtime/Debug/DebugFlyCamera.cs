using CityBuilder.World;
using UnityEngine;

namespace CityBuilder.DebugTools
{
    /// <summary>
    /// Free-fly debug camera for inspecting the world (the real city camera comes in PART 2).
    ///   Right mouse (hold) : look around          WASD : move        Q / E : down / up
    ///   Shift : fast        Ctrl : slow          Mouse wheel : change speed
    ///   1..6 : jump to points of interest (city centre, industry, lake, mountains, coast, overview)
    /// The camera never goes below the terrain / water surface.
    /// </summary>
    public class DebugFlyCamera : MonoBehaviour
    {
        public float baseSpeed = 40f;
        public float lookSensitivity = 2.2f;
        public float minClearance = 1.8f;

        float _yaw, _pitch;
        float _speedMul = 1f;

        // Unity space: +Z north. Zones come from world_unity.json (city centre ~(150,-252),
        // industry ~(-1580,-762), lake ~(1050,1018), mountains in the north, sea in the south).
        static readonly Vector3[] PoiPos =
        {
            new Vector3(150f, 110f, -1000f),   // city centre, looking north
            new Vector3(-1150f, 80f, -380f),   // industrial plain
            new Vector3(700f, 180f, 520f),     // lake
            new Vector3(-400f, 380f, 900f),    // mountains
            new Vector3(300f, 35f, -1500f),    // coast
            new Vector3(0f, 1600f, -3400f),    // overview
        };

        static readonly Vector3[] PoiLook =
        {
            new Vector3(150f, 25f, -252f),
            new Vector3(-1580f, 17f, -762f),
            new Vector3(1050f, 80f, 1018f),
            new Vector3(-600f, 400f, 2400f),
            new Vector3(700f, 0f, -2300f),
            new Vector3(0f, 0f, 0f),
        };

        public static string[] PoiNames = { "Sehir merkezi", "Sanayi", "Gol", "Daglar", "Sahil", "Genel bakis" };

        void Start()
        {
            var e = transform.rotation.eulerAngles;
            _yaw = e.y;
            _pitch = e.x > 180f ? e.x - 360f : e.x;
        }

        public void JumpTo(int index)
        {
            if (index < 0 || index >= PoiPos.Length) return;
            transform.position = PoiPos[index];
            var dir = (PoiLook[index] - PoiPos[index]).normalized;
            var rot = Quaternion.LookRotation(dir, Vector3.up).eulerAngles;
            _yaw = rot.y;
            _pitch = rot.x > 180f ? rot.x - 360f : rot.x;
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            ClampAboveGround();
        }

        void Update()
        {
            for (int i = 0; i < PoiPos.Length; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) JumpTo(i);

            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxisRaw("Mouse X") * lookSensitivity;
                _pitch -= Input.GetAxisRaw("Mouse Y") * lookSensitivity;
                _pitch = Mathf.Clamp(_pitch, -89f, 89f);
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            else
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            float wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f)
                _speedMul = Mathf.Clamp(_speedMul * Mathf.Pow(1.2f, wheel), 0.05f, 40f);

            Vector3 move = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) move += Vector3.forward;
            if (Input.GetKey(KeyCode.S)) move += Vector3.back;
            if (Input.GetKey(KeyCode.A)) move += Vector3.left;
            if (Input.GetKey(KeyCode.D)) move += Vector3.right;
            Vector3 world = transform.TransformDirection(move);
            if (Input.GetKey(KeyCode.E)) world += Vector3.up;
            if (Input.GetKey(KeyCode.Q)) world += Vector3.down;

            float speed = baseSpeed * _speedMul;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) speed *= 5f;
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) speed *= 0.2f;
            // move faster when high above the ground
            float ground = GroundHeight(transform.position);
            speed *= Mathf.Clamp(1f + (transform.position.y - ground) / 300f, 1f, 6f);

            transform.position += world * (speed * Time.unscaledDeltaTime);
            ClampAboveGround();
        }

        float GroundHeight(Vector3 p)
        {
            var grid = TerrainGrid.Instance;
            float h = grid != null ? grid.HeightAt(p.x, p.z, 0f) : 0f;
            float sea = WorldInfo.Instance != null ? WorldInfo.Instance.SeaLevel : 0f;
            return Mathf.Max(h, sea);
        }

        void ClampAboveGround()
        {
            var p = transform.position;
            float g = GroundHeight(p) + minClearance;
            if (p.y < g) { p.y = g; transform.position = p; }
        }

        public float SpeedMultiplier => _speedMul;
    }
}
