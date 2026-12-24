using UnityEngine;

namespace BoosterLandingComputer
{
    // Builds the transform ModuleGrappleNode captures along, because the stock grip pads do
    // not have one.
    //
    // Capture is a raycast. ModuleGrappleNode fires it from nodeTransform.position along
    // nodeTransform.forward over captureRange, and welds whatever it hits. So the whole
    // mechanism depends on one transform's +Z pointing out of the gripping face -- and when
    // FindModelTransform cannot find the name it is given, the module falls back to the part's
    // own transform and keeps running. Nothing fails; the ray simply fires along whatever
    // direction the part happens to call forward, misses, and the pad touches the booster
    // without ever gripping it. That is what the catch pads were doing, and the only sign of
    // it was one line in KSP.log.
    //
    // The pad models offer nothing better to aim at. Their only child transforms are the
    // variant meshes, which ModulePartVariants switches off, so a node parented to one would
    // stop existing the moment a player picked the other shape.
    //
    // Hence a node of our own: a child transform at a known place, pointing a known way,
    // independent of the art. It reports where it points in the part menu, because a capture
    // direction that cannot be seen is a capture direction that gets guessed at.
    public class ModuleCaptureNode : PartModule
    {
        // The name ModuleGrappleNode will look up. Must match its nodeTransformName.
        [KSPField]
        public string nodeName = "blcCaptureNode";

        // Which way the ray goes, in part-local axes. KSP parts take +Y as up, which for a pad
        // lying flat on an arm is out of its face.
        [KSPField]
        public string captureDirection = "0,1,0";

        // How far off the part's origin to start, along that direction. A node sunk inside the
        // pad's own collider would raycast into it and capture the pad.
        [KSPField]
        public float captureOffset = 0.05f;

        [KSPField(guiActive = true, guiActiveEditor = true, guiName = "Capture Node")]
        public string nodeReadout = "not built";

        private Transform node;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            BuildNode();
        }

        // Also in the editor, so the readout is answerable before launch rather than after a
        // flight has already been spent on it.
        public override void OnInitialize()
        {
            base.OnInitialize();
            if (node == null) BuildNode();
        }

        private void BuildNode()
        {
            if (part == null) return;

            Vector3 direction = ParseDirection(captureDirection);
            if (direction.sqrMagnitude < 1e-6f) direction = Vector3.up;
            direction.Normalize();

            // Under "model", not under the part. Part.FindModelTransform does not search the
            // part's children -- it searches the children of the part's "model" child:
            //
            //     FindModelTransform(name) => FindHeirarchyTransform(partTransform.Find("model"), name)
            //
            // A node parented straight to part.transform is a sibling of "model" and the lookup
            // cannot see it, which is the same failure as naming a transform that does not
            // exist: ModuleGrappleNode falls back to the part transform and rays off into
            // nowhere. The first version of this file got that wrong and cost a flight that had
            // already done the hard part.
            Transform model = part.transform.Find("model");
            Transform parent = model != null ? model : part.transform;

            // Reuse rather than stack up a new child every time OnStart runs -- it runs again
            // on every scene load, and on revert, and on undocking.
            if (node == null)
            {
                Transform existing = part.FindModelTransform(nodeName);
                node = existing != null ? existing : new GameObject(nodeName).transform;
            }

            node.name = nodeName;
            node.SetParent(parent, false);
            node.localPosition = direction * captureOffset;

            // LookRotation needs an up that is not the direction itself, or it returns identity
            // and the ray points somewhere arbitrary -- which is the bug this part exists to
            // fix, so it is worth not reintroducing here.
            Vector3 reference = Mathf.Abs(Vector3.Dot(direction, Vector3.forward)) > 0.99f
                ? Vector3.right
                : Vector3.forward;
            node.localRotation = Quaternion.LookRotation(direction, Vector3.Cross(direction, reference));

            // Says whether the grapple will actually find it, because "built" and "findable"
            // were different things here and only the log knew.
            bool findable = part.FindModelTransform(nodeName) != null;
            nodeReadout = findable
                ? $"{Describe(direction)}"
                : $"{Describe(direction)} -- NOT FOUND BY GRAPPLE";
        }

        private static Vector3 ParseDirection(string value)
        {
            if (string.IsNullOrEmpty(value)) return Vector3.up;

            string[] parts = value.Split(',');
            if (parts.Length != 3) return Vector3.up;

            float x, y, z;
            if (!float.TryParse(parts[0].Trim(), out x)) return Vector3.up;
            if (!float.TryParse(parts[1].Trim(), out y)) return Vector3.up;
            if (!float.TryParse(parts[2].Trim(), out z)) return Vector3.up;
            return new Vector3(x, y, z);
        }

        private static string Describe(Vector3 d)
        {
            if (d.y > 0.9f) return "part +Y (up)";
            if (d.y < -0.9f) return "part -Y (down)";
            if (d.x > 0.9f) return "part +X (right)";
            if (d.x < -0.9f) return "part -X (left)";
            if (d.z > 0.9f) return "part +Z (forward)";
            if (d.z < -0.9f) return "part -Z (back)";
            return $"{d.x:F2},{d.y:F2},{d.z:F2}";
        }

        public override string GetInfo()
        {
            return "Builds the transform the grapple captures along, since the pad models have "
                 + "none. Capture is a raycast out of this node's +Z.";
        }
    }
}
