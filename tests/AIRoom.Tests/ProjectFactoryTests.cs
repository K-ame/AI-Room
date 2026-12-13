using System;
using System.IO;
using AIRoom.Edit;
using AIRoom.Editing.Authoring;
using AIRoom.Core;
using AIRoom.Workbench;

namespace AIRoom.Tests
{
    public sealed class ProjectFactoryTests
    {
        [Spec("E-LIVE-04", "a blank project is editable and exportable without a shell, sample files or author license grant")]
        public void RoundTrip()
        {
            var root = Directory.CreateTempSubdirectory("airoom-create-").FullName;
            try
            {
                var project = ProjectFactory.Create(Path.Combine(root, "with spaces"), "test-1", "空白项目");
                using (var live = AuthoringSession.Open(project))
                {
                    Assert.Equal("空白项目", live.Manifest.Title);
                    Assert.Equal("test-1", live.Room.Id);
                    Assert.Equal("NOASSERTION", live.Manifest.License.Id);
                    Assert.Equal(0, live.Room.Objects.Count);
                    Assert.Equal(0, live.Scene.Instances.Count);
                    Assert.True(live.Apply(new AuthoringPlan
                    {
                        Schema = AuthoringPlan.SchemaId,
                        Operations = { new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "test" } } }
                    }).Ok);
                }
                var result = ProjectExporter.Export(project, Path.Combine(root, "result.airoom"));
                Assert.True(result.Ok, result.Message);
                Assert.True(File.Exists(result.Path));
            }
            finally { Directory.Delete(root, true); }
        }

        [Spec("E-LIVE-05", "invalid metadata and existing folders cannot be overwritten by project creation")]
        public void Refusal()
        {
            var root = Directory.CreateTempSubdirectory("airoom-create-").FullName;
            try
            {
                var path = Path.Combine(root, "test");
                Assert.Throws<ArgumentException>(() => ProjectFactory.Create(path, "../bad", "Test"));
                Assert.Throws<ArgumentException>(() => ProjectFactory.Create(path, "test", "  "));
                Assert.False(Directory.Exists(path));
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "user.txt"), "unchanged");
                Assert.Throws<IOException>(() => ProjectFactory.Create(path, "test", "Test"));
                Assert.Equal(1, Directory.GetFileSystemEntries(path).Length);
                Assert.Equal("unchanged", File.ReadAllText(Path.Combine(path, "user.txt")));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
