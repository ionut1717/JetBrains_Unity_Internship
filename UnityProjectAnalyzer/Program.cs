using System.IO;
using System.Collections.Generic;
using System.Text;
using YamlDotNet.RepresentationModel;

namespace UnityProjectAnalyzer
{
    public class SceneObject
    {
        public string? FileID { get; set; }
        public string? Name { get; set; }
        public string? ParentFileID { get; set; }
        public List<SceneObject> Children { get; set; } = new List<SceneObject>();
    }

    class Program
    {
        static void Main(string[] args)
        {
            if (args.Length != 2)
            {
                return;
            }

            string projectPath = args[0];
            string outputPath = args[1];

            ProcessSceneFiles(projectPath, outputPath);
            ProcessScripts(projectPath, outputPath);
        }

        private static void ProcessSceneFiles(string projectPath, string outputPath)
        {
            Directory.CreateDirectory(outputPath);

            var sceneFiles = Directory.GetFiles(projectPath, "*.unity", SearchOption.AllDirectories);

            foreach (var sceneFile in sceneFiles)
            {

                string hierarchyDump = ParseSceneHierarchy(sceneFile);

                string outputFileName = Path.GetFileName(sceneFile) + ".dump";
                string outputDumpFile = Path.Combine(outputPath, outputFileName);

                File.WriteAllText(outputDumpFile, hierarchyDump);
            }
        }

        private static string ParseSceneHierarchy(string sceneFilePath)
        {
            var gameObjects = new Dictionary<string, string>();
            var transforms = new Dictionary<string, SceneObject>();

            var yaml = new YamlStream();
            using (var reader = new StreamReader(sceneFilePath))
            {
                yaml.Load(reader);
            }

            foreach (var document in yaml.Documents)
            {
                if (document.RootNode.Anchor == null) continue;
                string fileID = document.RootNode.Anchor.Value;
                if (string.IsNullOrEmpty(fileID)) continue;

                if (document.RootNode is YamlMappingNode mapping)
                {
                    if (mapping.Children.TryGetValue(new YamlScalarNode("GameObject"), out var goValueNode))
                    {
                        var goNode = (YamlMappingNode)goValueNode;
                        var nameNode = (YamlScalarNode)goNode.Children[new YamlScalarNode("m_Name")];
                        gameObjects[fileID] = nameNode.Value!;
                    }
                    else if (mapping.Children.TryGetValue(new YamlScalarNode("Transform"), out var transformValueNode))
                    {
                        var transformNode = (YamlMappingNode)transformValueNode;
                        var goRefNode = (YamlMappingNode)transformNode.Children[new YamlScalarNode("m_GameObject")];
                        string goFileID = ((YamlScalarNode)goRefNode.Children[new YamlScalarNode("fileID")]).Value!;

                        var fatherRefNode = (YamlMappingNode)transformNode.Children[new YamlScalarNode("m_Father")];
                        string fatherFileID = ((YamlScalarNode)fatherRefNode.Children[new YamlScalarNode("fileID")]).Value!;

                        transforms[fileID] = new SceneObject
                        {
                            FileID = goFileID,
                            ParentFileID = fatherFileID
                        };
                    }
                }
            }

            var rootObjects = new List<SceneObject>();
            foreach (var transformEntry in transforms)
            {
                SceneObject currentObject = transformEntry.Value;

                if (gameObjects.TryGetValue(currentObject.FileID!, out string? name))
                {
                    currentObject.Name = name;
                }
                else
                {
                    currentObject.Name = "[NoName]";
                }

                if (currentObject.ParentFileID == "0")
                {
                    rootObjects.Add(currentObject);
                }
                else
                {
                    if (transforms.TryGetValue(currentObject.ParentFileID!, out SceneObject? parentObject))
                    {
                        parentObject.Children.Add(currentObject);
                    }
                }
            }

            var outputBuilder = new StringBuilder();
            foreach (var rootObj in rootObjects)
            {
                BuildHierarchyString(rootObj, 0, outputBuilder);
            }

            return outputBuilder.ToString().TrimEnd();
        }

        private static void BuildHierarchyString(SceneObject obj, int indentLevel, StringBuilder builder)
        {
            builder.Append(new string('-', indentLevel * 2));
            builder.AppendLine(obj.Name);

            foreach (var child in obj.Children)
            {
                BuildHierarchyString(child, indentLevel + 1, builder);
            }
        }

        private static void ProcessScripts(string projectPath, string outputPath)
        {
            var allScripts = new Dictionary<string, string>();
            var usedScriptGuids = new HashSet<string>();

            var metaFiles = Directory.GetFiles(projectPath, "*.cs.meta", SearchOption.AllDirectories);

            foreach (var metaFile in metaFiles)
            {
                try
                {
                    var yaml = new YamlStream();
                    using (var reader = new StreamReader(metaFile))
                    {
                        yaml.Load(reader);
                    }

                    var mapping = (YamlMappingNode)yaml.Documents[0].RootNode;
                    string guid = ((YamlScalarNode)mapping.Children[new YamlScalarNode("guid")]).Value!;

                    string csFilePath = metaFile.Substring(0, metaFile.Length - 5);

                    int assetsIndex = csFilePath.IndexOf("Assets", StringComparison.OrdinalIgnoreCase);
                    string relativePath = (assetsIndex != -1) ? csFilePath.Substring(assetsIndex) : csFilePath;

                    allScripts[guid] = relativePath.Replace('\\', '/');
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"    Error at parsing .meta {metaFile}: {ex.Message}");
                }
            }

            var sceneFiles = Directory.GetFiles(projectPath, "*.unity", SearchOption.AllDirectories);

            foreach (var sceneFile in sceneFiles)
            {
                try
                {
                    var yaml = new YamlStream();
                    using (var reader = new StreamReader(sceneFile))
                    {
                        yaml.Load(reader);
                    }

                    foreach (var document in yaml.Documents)
                    {
                        if (document.RootNode is YamlMappingNode mapping)
                        {
                            if (mapping.Children.TryGetValue(new YamlScalarNode("MonoBehaviour"), out var monoValueNode))
                            {
                                var monoNode = (YamlMappingNode)monoValueNode;

                                if (monoNode.Children.TryGetValue(new YamlScalarNode("m_Script"), out var scriptValueNode))
                                {
                                    var scriptNode = (YamlMappingNode)scriptValueNode;

                                    if (scriptNode.Children.TryGetValue(new YamlScalarNode("guid"), out var guidValueNode))
                                    {
                                        string guid = ((YamlScalarNode)guidValueNode).Value!;
                                        usedScriptGuids.Add(guid);
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"    Error at parsing {sceneFile}: {ex.Message}");
                }
            }

            var unusedScriptLines = new List<string>();
            unusedScriptLines.Add("Relative Path,GUID");

            foreach (var scriptEntry in allScripts)
            {
                if (!usedScriptGuids.Contains(scriptEntry.Key))
                {
                    unusedScriptLines.Add($"{scriptEntry.Value},{scriptEntry.Key}");
                }
            }

            string outputCsvFile = Path.Combine(outputPath, "UnusedScripts.csv");

            File.WriteAllLines(outputCsvFile, unusedScriptLines);
        }
    }
}