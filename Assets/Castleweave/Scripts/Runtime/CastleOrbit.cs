using CastlePCG.Documents;
using UnityEngine;

namespace CastlePCG.Runtime
{
    [RequireComponent(typeof(Camera))]
    public sealed class CastleOrbit : MonoBehaviour
    {
        [SerializeField, Min(.01f)] private float smoothing = .12f;
        private Vector3 pivot, goalPivot, pivotVelocity, center;
        private Vector2 extents;
        private float yaw = 32, pitch = 48, distance = 24;
        private float goalYaw = 32, goalPitch = 48, goalDistance = 24;
        private float yawVelocity, pitchVelocity, distanceVelocity, maxDistance = 80, ground;
        public float Sensitivity { get; set; } = .22f;
        public float PanSpeed { get; set; } = 14;

        public void Frame(CastleDocument doc, Transform anchor, bool immediate = false)
        {
            float width = doc.Width * doc.Grid.horizontal;
            float depth = doc.Depth * doc.Grid.horizontal;
            var corners = new[] { Vector3.zero, new Vector3(width, 0, 0),
                new Vector3(0, 0, depth), new Vector3(width, 0, depth) };
            var bounds = new Bounds(anchor.TransformPoint(doc.Origin), Vector3.zero);
            foreach (var corner in corners) bounds.Encapsulate(anchor.TransformPoint(doc.Origin + corner));
            ground = bounds.min.y;
            center = bounds.center;
            extents = new Vector2(bounds.extents.x, bounds.extents.z);
            float height = 1;
            foreach (var element in doc.Elements)
                height = Mathf.Max(height, anchor.TransformPoint(doc.Position(element)).y - ground + doc.Grid.floor);
            goalPivot = center + Vector3.up * Mathf.Clamp(height * .3f, .5f, 12);
            var camera = GetComponent<Camera>();
            float angle = camera.fieldOfView * Mathf.Deg2Rad * .5f;
            float vertical = (bounds.extents.magnitude * .7f + height * .5f) / Mathf.Tan(angle);
            float horizontal = bounds.extents.magnitude / (Mathf.Tan(angle) * Mathf.Max(.5f, camera.aspect));
            goalDistance = Mathf.Max(9, vertical, horizontal);
            maxDistance = Mathf.Max(35, goalDistance * 2.5f);
            if (!immediate) return;
            pivot = goalPivot;
            distance = goalDistance;
            pivotVelocity = Vector3.zero;
            distanceVelocity = 0;
            ApplyPose();
        }

        public void Orbit(Vector2 delta)
        {
            goalYaw += delta.x * Sensitivity;
            goalPitch = Mathf.Clamp(goalPitch - delta.y * Sensitivity, 10, 84);
        }

        public void Pan(Vector2 screenDelta)
        {
            var orientation = Quaternion.Euler(0, goalYaw, 0);
            float speed = goalDistance * .0018f * PanSpeed / 14;
            MovePivot(orientation * new Vector3(-screenDelta.x, 0, -screenDelta.y) * speed);
        }

        public void Walk(Vector2 input, float seconds)
        {
            var direction = Vector2.ClampMagnitude(input, 1);
            MovePivot(Quaternion.Euler(0, goalYaw, 0) * new Vector3(direction.x, 0, direction.y) * PanSpeed * seconds);
        }

        public void Zoom(float steps) => goalDistance = Mathf.Clamp(goalDistance * Mathf.Exp(-steps * .13f), 2.7f, maxDistance);

        private void MovePivot(Vector3 offset)
        {
            goalPivot += offset;
            goalPivot.x = Mathf.Clamp(goalPivot.x, center.x - extents.x - 6, center.x + extents.x + 6);
            goalPivot.z = Mathf.Clamp(goalPivot.z, center.z - extents.y - 6, center.z + extents.y + 6);
        }

        private void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            pivot = Vector3.SmoothDamp(pivot, goalPivot, ref pivotVelocity, smoothing, Mathf.Infinity, dt);
            yaw = Mathf.SmoothDampAngle(yaw, goalYaw, ref yawVelocity, smoothing, Mathf.Infinity, dt);
            pitch = Mathf.SmoothDamp(pitch, goalPitch, ref pitchVelocity, smoothing, Mathf.Infinity, dt);
            distance = Mathf.SmoothDamp(distance, goalDistance, ref distanceVelocity, smoothing, Mathf.Infinity, dt);
            ApplyPose();
        }

        private void ApplyPose()
        {
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            var position = pivot - rotation * Vector3.forward * distance;
            position.y = Mathf.Max(position.y, ground + .65f);
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(pivot - position, Vector3.up));
        }
    }
}
