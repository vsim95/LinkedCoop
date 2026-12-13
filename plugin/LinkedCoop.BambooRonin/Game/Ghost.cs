using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>A simple stand-in figure that shows where the other player is.</summary>
    public static class Ghost
    {
        private static GameObject root;
        private static Vector3 targetPosition;
        private static float targetYaw;
        private static bool hasPose;

        public static void Create(int otherPlayer)
        {
            Destroy();
            root = new GameObject("[LinkedCoop] Player " + otherPlayer);
            Color color = otherPlayer == 1 ? new Color(0.9f, 0.3f, 0.25f) : new Color(0.25f, 0.55f, 0.95f);
            Material material = CreateMaterial(color);
            AddPart(PrimitiveType.Capsule, new Vector3(0f, 0.85f, 0f), new Vector3(0.5f, 0.85f, 0.5f), material);
            AddPart(PrimitiveType.Sphere, new Vector3(0f, 1.75f, 0f), new Vector3(0.36f, 0.36f, 0.36f), material);
            // A stick out front, so you can tell which way they face.
            AddPart(PrimitiveType.Cube, new Vector3(0.25f, 1.1f, 0.45f), new Vector3(0.04f, 0.04f, 0.9f), CreateMaterial(Color.white));
            root.SetActive(false);
            hasPose = false;
        }

        public static void Destroy()
        {
            if (root)
            {
                Object.Destroy(root);
            }
            root = null;
        }

        public static void SetPose(Vector3 position, float yaw)
        {
            if (!root)
            {
                return;
            }
            targetPosition = position;
            targetYaw = yaw;
            if (!hasPose)
            {
                hasPose = true;
                root.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            }
        }

        /// <summary>Closer than this (metres, on the ground plane) the figure would fill the view, so it is hidden.</summary>
        private const float HideDistance = 1.3f;

        public static void Update(Camera viewer)
        {
            if (!root || !hasPose)
            {
                return;
            }
            float blend = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
            Transform transform = root.transform;
            transform.position = Vector3.Lerp(transform.position, targetPosition, blend);
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.Euler(0f, targetYaw, 0f), blend);

            // Both players start a run on the same spot: a figure standing on top of your own camera
            // would paint the whole screen in its colour.
            bool isVisible = true;
            if (viewer)
            {
                Vector3 offset = transform.position - viewer.transform.position;
                offset.y = 0f;
                isVisible = offset.sqrMagnitude > HideDistance * HideDistance;
            }
            if (root.activeSelf != isVisible)
            {
                root.SetActive(isVisible);
            }
        }

        private static void AddPart(PrimitiveType type, Vector3 localPosition, Vector3 localScale, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(type);
            Collider collider = part.GetComponent<Collider>();
            if (collider)
            {
                collider.enabled = false;
                Object.Destroy(collider);
            }
            part.transform.SetParent(root.transform, worldPositionStays: false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;
            Renderer renderer = part.GetComponent<Renderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (material)
            {
                renderer.sharedMaterial = material;
            }
        }

        private static Material CreateMaterial(Color color)
        {
            Shader shader = Shader.Find("HDRP/Lit");
            if (!shader)
            {
                shader = Shader.Find("HDRP/Unlit");
            }
            if (!shader)
            {
                shader = Shader.Find("Universal Render Pipeline/Lit");
            }
            if (!shader)
            {
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            }
            if (!shader)
            {
                shader = Shader.Find("Sprites/Default");
            }
            if (!shader)
            {
                return null;
            }
            Plugin.Log($"Partner figure uses shader '{shader.name}'.");
            var material = new Material(shader) { color = color };
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", color);
            }
            return material;
        }
    }
}
