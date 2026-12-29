using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("MoarPlumes")]
[assembly: AssemblyDescription("KSPBurst LLVM-12 AVX2 CPU optimization companion for Waterfall v0.11+ in KSP 1.12.5: global batch curve evaluation, True Sleep, dirty-checked Unity writes, cached render queues, and adaptive LOD.")]
[assembly: AssemblyCompany("rafonium")]
[assembly: AssemblyProduct("MoarPlumes")]
[assembly: ComVisible(false)]

[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

[assembly: KSPAssembly("MoarPlumes", 0, 1, 0)]
[assembly: KSPAssemblyDependency("MoarPlumes.Burst", 0, 1, 0)]
[assembly: KSPAssemblyDependency("Waterfall", 0, 11, 0)]
