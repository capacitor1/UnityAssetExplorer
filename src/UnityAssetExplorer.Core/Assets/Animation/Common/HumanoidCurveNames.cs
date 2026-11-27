// Humanoid binding attribute table: AnimeStudio.Utility/YAML/MuscleHelper.cs (MIT).
// See THIRD-PARTY-NOTICES.md. Naming is distinct from Avatar-dependent glTF retargeting.
using UnityAssetExplorer.Core.Assets.Common;

namespace UnityAssetExplorer.Core.Assets.Animation.Common;

internal static class HumanoidCurveNames
{
    private static readonly string[] Muscles =
    [ "Spine Front-Back", "Spine Left-Right", "Spine Twist Left-Right", "Chest Front-Back", "Chest Left-Right", "Chest Twist Left-Right",
      "UpperChest Front-Back", "UpperChest Left-Right", "UpperChest Twist Left-Right", "Neck Nod Down-Up", "Neck Tilt Left-Right", "Neck Turn Left-Right",
      "Head Nod Down-Up", "Head Tilt Left-Right", "Head Turn Left-Right", "Left Eye Down-Up", "Left Eye In-Out", "Right Eye Down-Up", "Right Eye In-Out",
      "Jaw Close", "Jaw Left-Right", "Left Upper Leg Front-Back", "Left Upper Leg In-Out", "Left Upper Leg Twist In-Out", "Left Lower Leg Stretch",
      "Left Lower Leg Twist In-Out", "Left Foot Up-Down", "Left Foot Twist In-Out", "Left Toes Up-Down", "Right Upper Leg Front-Back",
      "Right Upper Leg In-Out", "Right Upper Leg Twist In-Out", "Right Lower Leg Stretch", "Right Lower Leg Twist In-Out", "Right Foot Up-Down",
      "Right Foot Twist In-Out", "Right Toes Up-Down", "Left Shoulder Down-Up", "Left Shoulder Front-Back", "Left Arm Down-Up", "Left Arm Front-Back",
      "Left Arm Twist In-Out", "Left Forearm Stretch", "Left Forearm Twist In-Out", "Left Hand Down-Up", "Left Hand In-Out", "Right Shoulder Down-Up",
      "Right Shoulder Front-Back", "Right Arm Down-Up", "Right Arm Front-Back", "Right Arm Twist In-Out", "Right Forearm Stretch", "Right Forearm Twist In-Out",
      "Right Hand Down-Up", "Right Hand In-Out" ];
    private static readonly string[] Fingers = ["Thumb", "Index", "Middle", "Ring", "Little"];
    private static readonly string[] FingerDofs = ["1 Stretched", "Spread", "2 Stretched", "3 Stretched"];
    private static readonly string[] Bones = ["Spine", "Chest", "UpperChest", "Neck", "Head", "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToes",
        "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToes", "LeftShoulder", "LeftUpperArm", "LeftLowerArm", "LeftHand", "RightShoulder",
        "RightUpperArm", "RightLowerArm", "RightHand"];
    public static string? Name(uint attribute, UnityVersion version)
    {
        if (attribute < 42)
        {
            var prefix = attribute < 7 ? "Motion" : attribute < 14 ? "Root" :
                new[] { "LeftFoot", "RightFoot", "LeftHand", "RightHand" }[(attribute - 14) / 7];
            var component = (int)(attribute % 7);
            return prefix + (component < 3 ? "T." + "xyz"[component] : "Q." + "xyzw"[component - 3]);
        }
        var adjusted = (long)attribute;
        if (!version.AtLeast(5, 6) && adjusted >= 48) adjusted += 3;
        if (adjusted < 97) return Muscles[(int)adjusted - 42];
        if (adjusted < 137)
        {
            var finger = (int)adjusted - 97;
            return (finger / 20 == 0 ? "LeftHand." : "RightHand.") + Fingers[finger % 20 / 4] + "." + FingerDofs[finger % 4];
        }
        // Older TDoF layouts need version-specific remaps; do not guess those names.
        if (!version.AtLeast(2017, 3)) return null;
        var bone = adjusted - 137;
        return bone < (long)Bones.Length * 3 ? Bones[bone / 3] + "TDOF." + "xyz"[(int)(bone % 3)] : null;
    }
}
