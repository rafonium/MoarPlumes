using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("MoarPlumes.Burst")]
[assembly: AssemblyDescription("KSPBurst LLVM-12 AVX2 batch curve, randomness, integrator, UV-scroll, and render-queue math kernels for MoarPlumes.")]
[assembly: AssemblyCompany("rafonium")]
[assembly: AssemblyProduct("MoarPlumes")]
[assembly: ComVisible(false)]

[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

[assembly: KSPAssembly("MoarPlumes.Burst", 0, 1, 0)]
[assembly: KSPAssemblyDependency("KSPBurst", 1, 7, 4)]
