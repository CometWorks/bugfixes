using System;

[assembly: SEVulkan.DualRenderer]

namespace SEVulkan;

// SE-Vulkan checks the full attribute name in assembly metadata before choosing a renderer.
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class DualRendererAttribute : Attribute { }
