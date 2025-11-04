using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using YamlDotNet.RepresentationModel;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UnityProjectAnalyzer
{
    public class SceneObject
    {
        public string? FileID { get; set; }
        public string? Name { get; set; }
        public string? ParentFileID { get; set; }
        public List<SceneObject> Children { get; set; } = new List<SceneObject>();
    }

    public static class ScriptFieldParser
    {
        private static readonly Dictionary<string, HashSet<string>> _fieldCache = new Dictionary<string, HashSet<string>>();

        public static HashSet<string> GetFieldNames(string filePath)
        {
            if (_fieldCache.TryGetValue(filePath, out var cachedFields))
            {
                return cachedFields;
            }

            var fields = new HashSet<string>();
            try
            {
                string code = File.ReadAllText(filePath);
                SyntaxTree tree = CSharpSyntaxTree.ParseText(code);
                var root = tree.GetRoot();

                var classNode = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .FirstOrDefault(c => c.BaseList?.Types
                        .Any(t => t.Type.ToString() == "MonoBehaviour") ?? false);

                if (classNode != null)
                {
                    var fieldDeclarations = classNode.DescendantNodes().OfType<FieldDeclarationSyntax>();
                    foreach (var field in fieldDeclarations)
                    {
                        foreach (var variable in field.Declaration.Variables)
                        {
                            fields.Add(variable.Identifier.Text);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error Roslyn {filePath}: {ex.Message}");
            }

            _fieldCache[filePath] = fields;
            return fields;
        }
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
                try
                {
                    string hierarchyDump = ParseSceneHierarchy(sceneFile);
                    string outputFileName = Path.GetFileName(sceneFile) + ".dump";
                    string outputDumpFile = Path.Combine(outputPath, outputFileName);
                    File.WriteAllText(outputDumpFile, hierarchyDump);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error Scene {sceneFile}: {ex.Message}");
                }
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
            var validUsedScriptGuids = new HashSet<string>();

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
                    Console.WriteLine($"Error .meta {metaFile}: {ex.Message}");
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
                                string scriptGuid = "";

                                if (monoNode.Children.TryGetValue(new YamlScalarNode("m_Script"), out var scriptValueNode))
                                {
                                    var scriptNode = (YamlMappingNode)scriptValueNode;
                                    if (scriptNode.Children.TryGetValue(new YamlScalarNode("guid"), out var guidValueNode))
                                    {
                                        scriptGuid = ((YamlScalarNode)guidValueNode).Value!;
                                    }
                                }

                                if (string.IsNullOrEmpty(scriptGuid) || !allScripts.ContainsKey(scriptGuid))
                                {
                                    continue;
                                }

                                if (validUsedScriptGuids.Contains(scriptGuid))
                                {
                                    continue;
                                }

                                string scriptPath = allScripts[scriptGuid];
                                string fullScriptPath = Path.Combine(Path.GetFullPath(projectPath), scriptPath.Replace('/', Path.DirectorySeparatorChar));

                                if (!File.Exists(fullScriptPath))
                                {
                                    continue;
                                }

                                HashSet<string> actualFields = ScriptFieldParser.GetFieldNames(fullScriptPath);
                                bool allFieldsAreValid = true;

                                foreach (var childNode in monoNode.Children)
                                {
                                    string savedFieldName = ((YamlScalarNode)childNode.Key).Value!;

                                    if (savedFieldName.StartsWith("m_")) continue;

                                    if (!actualFields.Contains(savedFieldName))
                                    {
                                        allFieldsAreValid = false;
                                        break;
                                    }
                                }

                                if (allFieldsAreValid)
                                {
                                    validUsedScriptGuids.Add(scriptGuid);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error scanning scripts {sceneFile}: {ex.Message}");
                }
            }

            var unusedScriptLines = new List<string>();
            unusedScriptLines.Add("Relative Path,GUID");

            foreach (var scriptEntry in allScripts)
            {
                if (!validUsedScriptGuids.Contains(scriptEntry.Key))
                {
                    unusedScriptLines.Add($"{scriptEntry.Value},{scriptEntry.Key}");
                }
            }
            string outputCsvFile = Path.Combine(outputPath, "UnusedScripts.csv");
            File.WriteAllLines(outputCsvFile, unusedScriptLines);
        }
    }
}