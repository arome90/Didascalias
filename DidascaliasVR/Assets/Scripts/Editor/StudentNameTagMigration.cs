using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Migración de un solo uso: mueve la NameTag al prefab base de Student para que todas las
/// variantes la hereden en vez de tener cada una su propia copia.
///
/// Qué hace:
///  1. En Student.prefab sustituye la NameTag antigua (que colgaba de un hueso de 'root') por una copia
///     de la NameTag de la variante plantilla, colgada directamente de la raíz del prefab, y añade el
///     componente NameTagFollow para que siga la cabeza en tiempo de ejecución.
///  2. Copia en el base las referencias que la plantilla tenía hacia su NameTag (Student._nameTag, textos de debug...).
///  3. En cada variante: redirige las referencias a la NameTag heredada, revierte esas sobrescrituras,
///     guarda en NameTagFollow el hueso y el offset de su modelo, y borra la NameTag propia.
///
/// Haz commit (o copia de seguridad) de los prefabs antes de ejecutarlo.
/// </summary>
public static class StudentNameTagMigration
{
    const string BasePrefabPath = "Assets/Prefabs/StudentRelated/Student.prefab";
    const string TemplateVariantPath = "Assets/Prefabs/StudentRelated/Student Boy_Variant1.prefab";
    const string VariantsFolder = "Assets/Prefabs/StudentRelated";
    const string NameTagName = "NameTag";

    /// <summary> Referencia serializada de un componente hacia un objeto de la NameTag </summary>
    struct NameTagReference
    {
        public string OwnerPath;      // ruta del GameObject dueño, relativa a la raíz del prefab
        public Type OwnerType;
        public int OwnerIndex;        // índice entre los componentes del mismo tipo en ese GameObject
        public string PropertyPath;
        public string TargetPath;     // ruta del objeto referenciado, relativa a la NameTag
        public Type TargetType;       // typeof(GameObject) o el tipo de componente
        public bool OwnerIsAdded;     // el componente lo añade la variante (no viene del base)
    }

    [MenuItem("Tools/Students/Migrate NameTag to base prefab")]
    static void Migrate()
    {
        List<string> variants = FindVariantPaths();

        if (!EditorUtility.DisplayDialog("Migrate Student NameTag",
                $"Se modificará {BasePrefabPath} y {variants.Count} variantes:\n\n" +
                string.Join("\n", variants.Select(System.IO.Path.GetFileNameWithoutExtension)) +
                "\n\nAsegúrate de tener los prefabs commiteados antes de continuar.",
                "Migrar", "Cancelar"))
            return;

        StringBuilder log = new StringBuilder("[NameTag migration]\n");
        try
        {
            MigrateBase(log);
        }
        catch (Exception e)
        {
            Debug.LogError($"[NameTag migration] Base prefab failed, variants untouched: {e}");
            return;
        }
        AssetDatabase.SaveAssets();

        // las variantes se procesan con el base ya guardado e importado, para que hereden la NameTag nueva
        for (int i = 0; i < variants.Count; ++i)
        {
            EditorUtility.DisplayProgressBar("Migrate Student NameTag", variants[i], (float)i / variants.Count);
            try { MigrateVariant(variants[i], log); }
            catch (Exception e) { log.AppendLine($"  ERROR in {variants[i]}: {e}"); }
        }
        EditorUtility.ClearProgressBar();
        AssetDatabase.SaveAssets();

        Debug.Log(log.ToString());
    }

    // ------------------------------------------------------------------ base

    static void MigrateBase(StringBuilder log)
    {
        GameObject baseRoot = PrefabUtility.LoadPrefabContents(BasePrefabPath);
        GameObject templateRoot = PrefabUtility.LoadPrefabContents(TemplateVariantPath);
        try
        {
            Transform templateTag = FindOwnNameTag(templateRoot.transform);
            if (!templateTag) throw new Exception($"No own NameTag found in template {TemplateVariantPath}");

            List<NameTagReference> templateRefs = CollectReferences(templateRoot.transform, templateTag);

            // hueso y offset del base: los de la NameTag antigua (colgaba de la cabeza del modelo base)
            Transform oldTag = NameTagFollow.FindDeepChild(baseRoot.transform, NameTagName);
            Transform baseBone = oldTag ? oldTag.parent : FindHumanoidHead(baseRoot);
            Vector3 baseOffset = oldTag && baseBone
                ? Quaternion.Inverse(baseRoot.transform.rotation) * (oldTag.position - baseBone.position)
                : new Vector3(0.0f, 0.45f, 0.0f);

            if (oldTag)
            {
                Object.DestroyImmediate(oldTag.gameObject);
                log.AppendLine("  Base: old NameTag removed");
            }

            // copia de la NameTag de la plantilla, ahora hija directa de la raíz del prefab
            GameObject newTag = Object.Instantiate(templateTag.gameObject, baseRoot.transform, false);
            newTag.name = NameTagName;
            newTag.transform.localRotation = Quaternion.identity;
            newTag.transform.localScale = templateTag.localScale;
            newTag.transform.position = baseBone
                ? baseBone.position + baseRoot.transform.rotation * baseOffset
                : baseRoot.transform.position + baseOffset;

            // referencias del base hacia la NameTag nueva
            foreach (NameTagReference r in templateRefs)
            {
                if (r.OwnerIsAdded) continue; // componentes que solo existen en la variante
                Component owner = FindOwner(baseRoot.transform, r);
                Object target = FindTarget(newTag.transform, r);
                if (!owner || !target)
                {
                    log.AppendLine($"  Base: could not rewire {r.OwnerType.Name}.{r.PropertyPath} ({r.OwnerPath})");
                    continue;
                }
                SerializedObject so = new SerializedObject(owner);
                so.FindProperty(r.PropertyPath).objectReferenceValue = target;
                so.ApplyModifiedPropertiesWithoutUndo();
                log.AppendLine($"  Base: {r.OwnerType.Name}.{r.PropertyPath} -> NameTag/{r.TargetPath}");
            }

            // componente que sigue la cabeza, en el mismo GameObject que Student
            Student student = baseRoot.GetComponentInChildren<Student>(true);
            GameObject followHost = student ? student.gameObject : baseRoot;
            NameTagFollow follow = followHost.GetComponent<NameTagFollow>();
            if (!follow) follow = followHost.AddComponent<NameTagFollow>();

            SerializedObject followSo = new SerializedObject(follow);
            followSo.FindProperty("_nameTagRoot").objectReferenceValue = newTag.transform;
            followSo.FindProperty("_followBoneName").stringValue = baseBone ? baseBone.name : "";
            followSo.FindProperty("_boneOffset").vector3Value = baseOffset;
            followSo.ApplyModifiedPropertiesWithoutUndo();

            log.AppendLine($"  Base: NameTag copied from template, follows '{(baseBone ? baseBone.name : "humanoid head")}' offset {baseOffset}");

            PrefabUtility.SaveAsPrefabAsset(baseRoot, BasePrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(templateRoot);
            PrefabUtility.UnloadPrefabContents(baseRoot);
        }
    }

    // ------------------------------------------------------------------ variants

    static void MigrateVariant(string path, StringBuilder log)
    {
        string label = System.IO.Path.GetFileNameWithoutExtension(path);
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            Transform ownTag = FindOwnNameTag(root.transform);
            Transform inheritedTag = FindInheritedNameTag(root.transform);

            if (!inheritedTag)
            {
                log.AppendLine($"  {label}: no inherited NameTag (was the base migrated?), skipped");
                return;
            }
            if (!ownTag)
            {
                log.AppendLine($"  {label}: no own NameTag, nothing to do");
                return;
            }

            // 1. referencias: apuntar a la NameTag heredada y quitar la sobrescritura si ya coincide con el base
            foreach (NameTagReference r in CollectReferences(root.transform, ownTag))
            {
                Component owner = FindOwner(root.transform, r);
                Object target = FindTarget(inheritedTag, r);
                if (!owner) continue;

                SerializedObject so = new SerializedObject(owner);
                SerializedProperty prop = so.FindProperty(r.PropertyPath);

                if (!r.OwnerIsAdded && prop.prefabOverride)
                {
                    PrefabUtility.RevertPropertyOverride(prop, InteractionMode.AutomatedAction);
                    so.Update();
                    prop = so.FindProperty(r.PropertyPath);
                }

                if (target && prop.objectReferenceValue != target)
                {
                    prop.objectReferenceValue = target;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                else if (!target)
                {
                    log.AppendLine($"  {label}: NameTag/{r.TargetPath} not found in base NameTag, {r.OwnerType.Name}.{r.PropertyPath} needs manual fix");
                }
            }

            // 2. hueso y offset propios del modelo de la variante
            NameTagFollow follow = root.GetComponentInChildren<NameTagFollow>(true);
            if (follow && ownTag.parent)
            {
                Transform bone = ownTag.parent;
                Vector3 offset = Quaternion.Inverse(root.transform.rotation) * (ownTag.position - bone.position);

                SerializedObject followSo = new SerializedObject(follow);
                SerializedProperty boneProp = followSo.FindProperty("_followBoneName");
                SerializedProperty offsetProp = followSo.FindProperty("_boneOffset");
                if (boneProp.stringValue != bone.name) boneProp.stringValue = bone.name;
                if ((offsetProp.vector3Value - offset).sqrMagnitude > 1e-6f) offsetProp.vector3Value = offset;
                followSo.ApplyModifiedPropertiesWithoutUndo();

                log.AppendLine($"  {label}: follows '{bone.name}' offset {offset}");
            }

            // 3. fuera la NameTag propia
            Object.DestroyImmediate(ownTag.gameObject);
            PrefabUtility.RemoveUnusedOverrides(new[] { root }, InteractionMode.AutomatedAction);

            PrefabUtility.SaveAsPrefabAsset(root, path);
            log.AppendLine($"  {label}: own NameTag removed");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    // ------------------------------------------------------------------ helpers

    static List<string> FindVariantPaths()
    {
        GameObject baseAsset = AssetDatabase.LoadAssetAtPath<GameObject>(BasePrefabPath);
        List<string> result = new List<string>();

        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { VariantsFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (path == BasePrefabPath || path.Contains("UNUSED")) continue;

            GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (PrefabUtility.GetPrefabAssetType(asset) != PrefabAssetType.Variant) continue;
            if (PrefabUtility.GetCorrespondingObjectFromSource(asset) != baseAsset) continue;

            result.Add(path);
        }
        result.Sort();
        return result;
    }

    /// <summary> NameTag añadida por la propia variante (no viene de ningún prefab) </summary>
    static Transform FindOwnNameTag(Transform root)
    {
        return root.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t.name == NameTagName && PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject) == null);
    }

    /// <summary> NameTag que viene del prefab base </summary>
    static Transform FindInheritedNameTag(Transform root)
    {
        return root.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t.name == NameTagName && PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject) != null);
    }

    static Transform FindHumanoidHead(GameObject root)
    {
        foreach (Animator animator in root.GetComponentsInChildren<Animator>(true))
            if (animator.avatar && animator.avatar.isHuman)
                return animator.GetBoneTransform(HumanBodyBones.Head);
        return null;
    }

    /// <summary>
    /// Busca todas las referencias serializadas, desde componentes de fuera de la NameTag,
    /// hacia objetos o componentes de dentro de la NameTag
    /// </summary>
    static List<NameTagReference> CollectReferences(Transform root, Transform nameTag)
    {
        List<NameTagReference> refs = new List<NameTagReference>();

        foreach (Component comp in root.GetComponentsInChildren<Component>(true))
        {
            if (!comp || comp is Transform || comp.transform.IsChildOf(nameTag)) continue;

            SerializedObject so = new SerializedObject(comp);
            SerializedProperty it = so.GetIterator();
            while (it.Next(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;

                Object value = it.objectReferenceValue;
                Transform targetTransform =
                    value is GameObject go ? go.transform :
                    value is Component c ? c.transform : null;
                if (!targetTransform || !targetTransform.IsChildOf(nameTag)) continue;

                refs.Add(new NameTagReference
                {
                    OwnerPath = GetPath(comp.transform, root),
                    OwnerType = comp.GetType(),
                    OwnerIndex = Array.IndexOf(comp.GetComponents(comp.GetType()), comp),
                    PropertyPath = it.propertyPath,
                    TargetPath = GetPath(targetTransform, nameTag),
                    TargetType = value.GetType(),
                    OwnerIsAdded = PrefabUtility.GetCorrespondingObjectFromSource(comp) == null,
                });
            }
        }
        return refs;
    }

    static Component FindOwner(Transform root, NameTagReference r)
    {
        Transform t = string.IsNullOrEmpty(r.OwnerPath) ? root : root.Find(r.OwnerPath);
        if (!t) return null;
        Component[] comps = t.GetComponents(r.OwnerType);
        return r.OwnerIndex >= 0 && r.OwnerIndex < comps.Length ? comps[r.OwnerIndex] : null;
    }

    static Object FindTarget(Transform nameTag, NameTagReference r)
    {
        Transform t = string.IsNullOrEmpty(r.TargetPath) ? nameTag : nameTag.Find(r.TargetPath);
        if (!t) return null;
        if (r.TargetType == typeof(GameObject)) return t.gameObject;
        return t.GetComponent(r.TargetType);
    }

    static string GetPath(Transform t, Transform root)
    {
        if (t == root) return "";
        List<string> parts = new List<string>();
        while (t && t != root)
        {
            parts.Add(t.name);
            t = t.parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }
}
