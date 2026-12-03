# Optional Spine Editor regressions

This development-only assembly is outside the distributed UPM package. It is enabled
for the same spine-unity 4.1.x and 4.2.x release lines as the integration.
It does not install or redistribute Spine and does not use runtime stubs.

Run `SpineEditorChannelTests` in EditMode with Unity Test Framework. On Unity
6000.0.62f1 the suite passed with spine-unity/spine-csharp 4.1.43/4.1.2 and
4.2.121/4.2.37. The core `FacadeChannelTests` also passed with spine-unity 4.0.0,
4.3.124 and no Spine package. In those configurations Unity excludes the two integration
assemblies and this test assembly. To reproduce the supported configurations, copy
this folder into a separate Unity test project referencing the local Simply Localize
package, those Spine packages and `com.unity.test-framework`. Keep the project path
short enough for Unity/.NET file operations and their temporary backup filenames.

The tests create and remove their own small PNG/config/table fixtures. They cover
actual extraction pixels and import settings, error handling, stable bindings and
channel fallback. They do not validate production skeleton rendering or runtime
skin/resource lifecycles; those require separate integration acceptance.
