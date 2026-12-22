using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using BIMassist.Ava.Core;

internal static class TemplateSaveTests
{
    internal static void Run(Action<string, Action> test, string root)
    {
        test("failed template preparation leaves the previous bytes and removes staging", () => InDirectory(root, directory =>
        {
            var template = new AvaTemplate();
            string path = Path.Combine(directory, "existing.json");
            TemplateJson.Save(path, template);
            var original = File.ReadAllBytes(path);
            var destination = AvaTemplateDestination.Choose(path, template, [], _ => true)!;
            var writeFailure = new IOException("Simulated write failure");
            try
            {
                destination.SavePrepared(path, template, [], output => { output.WriteByte(0); throw writeFailure; });
                throw new Exception("Template preparation failure was ignored");
            }
            catch (IOException ex) when (ReferenceEquals(ex, writeFailure)) { }
            Check(Directory.GetFiles(directory).SequenceEqual([path]) && original.SequenceEqual(File.ReadAllBytes(path)),
                "Failed staging damaged the previous template or left a staging file");
        }));

        test("new template consent never replaces a file arriving during preparation", () => InDirectory(root, directory =>
        {
            var template = new AvaTemplate();
            string path = Path.Combine(directory, "new.json");
            var destination = AvaTemplateDestination.Choose(path, template, [], _ => throw new Exception("No existing file"))!;
            try
            {
                destination.SavePrepared(path, template, [], output => { output.WriteByte(0); File.WriteAllText(path, "Late arrival"); });
                throw new Exception("Publication replaced a file after choosing a new name");
            }
            catch (IOException) { }
            Check(Directory.GetFiles(directory).SequenceEqual([path]) && File.ReadAllText(path) == "Late arrival", "Late arrival was lost or staging leaked");
        }));

        test("lost remote rename reply preserves staging bytes when its handle now names the target", () => InDirectory(root, directory =>
        {
            string path = Path.Combine(directory, "published.json");
            using var files = AvaTemplateWindows.OpenDirectory(path);
            using var staged = files.CreateStaging(".ava-template-simulated.tmp");
            using (var stream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(staged.DangerousGetHandle(), ownsHandle: false), FileAccess.ReadWrite))
            {
                stream.Write("published bytes"u8);
                stream.Flush(true);
            }
            try
            {
                // Simulate SMB completing the server-side rename and losing its reply.
                files.RenameSibling(staged, "published.json");
                throw new IOException("Simulated lost SMB response after remote completion");
            }
            catch (IOException ex) when (ex.Message.Contains("Simulated lost SMB", StringComparison.Ordinal)) { }
            bool removed = files.TryDeleteStagingIfStillNamed(staged, ".ava-template-simulated.tmp", "published.json");
            using var published = AvaExportWindows.BorrowReadStream(staged);
            published.Position = 0;
            using var text = new StreamReader(published);
            Check(!removed && files.IsSameFileAt(staged, "published.json") && text.ReadToEnd() == "published bytes",
                "Cleanup deleted a file that had already been published after a lost rename reply (final path: "
                + AvaExportWindows.FinalPath(staged, 4) + ", removed: " + removed + ")");
        }));

        test("relative native publication and restoration never replace a late arrival, retaining the original at the reported path", () => InDirectory(root, directory =>
        {
            string path = Path.Combine(directory, "target.json"), recovery = Path.Combine(directory, "known.recovery.bak");
            File.WriteAllText(path, "Previous bytes");
            using (var files = AvaTemplateWindows.OpenDirectory(path))
            using (var staged = files.CreateStaging("staged.tmp"))
            using (var original = files.OpenTarget("target.json", forRename: true)!)
            {
                try
                {
                    AvaExportDestination.PublishReplacement(() => files.RenameSibling(original, "known.recovery.bak"), () =>
                    {
                        File.WriteAllText(path, "Late arrival");
                        files.RenameSibling(staged, "target.json");
                    }, () => files.RenameSibling(original, "target.json"), recovery);
                    throw new Exception("Native publication or rollback replaced the late arrival");
                }
                catch (IOException ex) when (ex.Message.Contains(recovery, StringComparison.Ordinal)) { }
            }
            Check(File.ReadAllText(path) == "Late arrival" && File.ReadAllText(recovery) == "Previous bytes",
                "The inserted file or the original recovery bytes did not survive");
        }));

        test("a catalog stamp protects matching bytes even at a renamed valid JSON target", () => InDirectory(root, directory =>
        {
            string path = Path.Combine(directory, "renamed.json");
            TemplateJson.Save(path, new AvaTemplate());
            var bytes = File.ReadAllBytes(path);
            var template = new AvaTemplate { LvCatalog = new(new("source.json", "fixture", Convert.ToHexString(SHA256.HashData(bytes))), []) };
            try
            {
                AvaTemplateDestination.Choose(path, template, [], _ => throw new Exception("Source acquired overwrite consent"));
                throw new Exception("Source yielded an authorized template destination");
            }
            catch (InvalidDataException) { }
            Check(bytes.SequenceEqual(File.ReadAllBytes(path)), "Source bytes were changed");
        }));

        test("confirmed replacement of a downloaded AVA template preserves Zone.Identifier", () => InDirectory(root, directory =>
        {
            string path = Path.Combine(directory, "downloaded.json");
            const string zone = ":Zone.Identifier";
            byte[] provenance = "[ZoneTransfer]\r\nZoneId=3\r\n"u8.ToArray();
            TemplateJson.Save(path, new AvaTemplate { Name = "Downloaded" });
            File.WriteAllBytes(path + zone, provenance);
            var replacement = new AvaTemplate { Name = "Updated" };
            Check(AvaTemplateDestination.Choose(path, replacement, [], _ => false) == null, "Decline must not authorize replacement");
            Check(TemplateJson.Load(path).Name == "Downloaded" && File.ReadAllBytes(path + zone).SequenceEqual(provenance),
                "Declined replacement changed the existing template or its provenance");
            var destination = AvaTemplateDestination.Choose(path, replacement, [], _ => true)!;
            destination.SavePrepared(path, replacement, [], output => output.Write(System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(replacement))));
            Check(TemplateJson.Load(path).Name == "Updated" && File.ReadAllBytes(path + zone).SequenceEqual(provenance),
                "Confirmed replacement must preserve the download provenance and publish the new JSON");
            Check(Directory.GetFiles(directory).SequenceEqual([path]), "Confirmed replacement left a staging or recovery file");
        }));

        test("an unrecognized named stream still blocks AVA template replacement", () => InDirectory(root, directory =>
        {
            string path = Path.Combine(directory, "unknown-stream.json");
            const string stream = ":Unknown";
            byte[] metadata = [7, 42];
            TemplateJson.Save(path, new AvaTemplate { Name = "Protected by metadata" });
            File.WriteAllBytes(path + stream, metadata);
            var destination = AvaTemplateDestination.Choose(path, new AvaTemplate(), [], _ => true)!;
            try
            {
                destination.SavePrepared(path, new AvaTemplate(), [], output => output.WriteByte(0));
                throw new Exception("An unsupported stream was silently discarded");
            }
            catch (IOException) { }
            Check(TemplateJson.Load(path).Name == "Protected by metadata" && File.ReadAllBytes(path + stream).SequenceEqual(metadata),
                "Rejected replacement changed the existing template or its metadata");
        }));

        if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEST_DOWNLOAD_FIXTURE") is { Length: > 0 } downloaded)
            test("a disposable copy of the supplied download can be replaced without editing the original", () => InDirectory(root, directory =>
            {
                const string zone = ":Zone.Identifier";
                string path = Path.Combine(directory, "download copy.json");
                var (template, before) = TemplateJson.LoadSnapshot(downloaded);
                byte[] provenance = File.ReadAllBytes(downloaded + zone);
                File.Copy(downloaded, path);
                Check(File.ReadAllBytes(path + zone).SequenceEqual(provenance), "Fixture copy did not preserve the download metadata");
                template.Name += " (disposable save test)";
                var destination = AvaTemplateDestination.Choose(path, template, [downloaded], _ => true)!;
                var bytes = System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(template));
                destination.SavePrepared(path, template, [downloaded], output => output.Write(bytes));
                Check(File.ReadAllBytes(path).SequenceEqual(bytes) && File.ReadAllBytes(path + zone).SequenceEqual(provenance),
                    "Saved copy did not preserve exact JSON and download metadata");
                Check(TemplateJson.LoadSnapshot(downloaded).Hash == before && File.ReadAllBytes(downloaded + zone).SequenceEqual(provenance),
                    "Original fixture was modified");
            }));

        if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEST_NETWORK_DIR") is { Length: > 0 } networkRoot)
            test("mapped network directory creates and explicitly replaces an AVA template", () =>
            {
                string directory = Path.Combine(networkRoot, ".bimassist-save-probe-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                try
                {
                    string path = Path.Combine(directory, "network-template.json");
                    var first = new AvaTemplate { Name = "Network create probe" };
                    byte[] firstBytes = System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(first));
                    AvaTemplateDestination.Choose(path, first, [], _ => throw new Exception("New network target prompted for replacement"))!
                        .SavePrepared(path, first, [], output => output.Write(firstBytes));
                    Check(File.ReadAllBytes(path).SequenceEqual(firstBytes), "New network target did not round-trip exact bytes");

                    string metadata;
                    using (var files = AvaTemplateWindows.OpenDirectory(path))
                    using (var existing = files.OpenTarget(Path.GetFileName(path), forRename: false)!)
                    using (var staged = files.CreateStaging(".ava-metadata-probe.tmp"))
                    using (var oldStream = AvaExportWindows.BorrowReadStream(existing))
                    using (var newStream = AvaExportWindows.BorrowReadStream(staged))
                    {
                        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
                        const AccessControlSections accessOnly = AccessControlSections.Access;
                        metadata = "existing=" + AvaExportWindows.GetAttributes(existing) + "/" + oldStream.GetAccessControl().GetSecurityDescriptorSddlForm(sections)
                            + "; staged=" + AvaExportWindows.GetAttributes(staged) + "/" + newStream.GetAccessControl().GetSecurityDescriptorSddlForm(sections)
                            + "; dacl=" + oldStream.GetAccessControl().GetSecurityDescriptorSddlForm(accessOnly)
                            + "/" + newStream.GetAccessControl().GetSecurityDescriptorSddlForm(accessOnly)
                            + "; namedStreams=" + AvaExportWindows.HasNamedStream(existing);
                        _ = AvaExportWindows.MarkForDeletion(staged);
                    }

                    var replacement = new AvaTemplate { Name = "Network overwrite probe" };
                    byte[] replacementBytes = System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(replacement));
                    int prompts = 0;
                    try
                    {
                        AvaTemplateDestination.Choose(path, replacement, [], selected => { Check(selected == path, "Network prompt named a different path"); prompts++; return true; })!
                            .SavePrepared(path, replacement, [], output => output.Write(replacementBytes));
                    }
                    catch (IOException ex) { throw new Exception("Network replacement failed after consent (" + metadata + "): " + ex.Message); }
                    Check(prompts == 1 && File.ReadAllBytes(path).SequenceEqual(replacementBytes),
                        "Confirmed network replacement did not publish exact bytes");
                }
                finally { Directory.Delete(directory, recursive: true); }
            });
    }

    private static void InDirectory(string root, Action<string> action)
    {
        string directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }
}
