using UnityEngine;

//Client-side look of rats and traps, built from primitives like HotDogPellet.
//shortcut: placeholder art, swap Create/CreateTrap for real prefabs when there are models
public class RatVisual : MonoBehaviour
{
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly Color FurColor = new Color(0.38f, 0.32f, 0.28f);
    private static readonly Color HurtColor = new Color(0.7f, 0.1f, 0.1f);
    private static readonly Color GluedColor = new Color(0.9f, 0.8f, 0.3f);
    private static readonly Color SkinColor = new Color(0.95f, 0.6f, 0.65f);

    private Transform body;
    private Renderer[] furRenderers;
    private MaterialPropertyBlock propertyBlock;
    private RatData data;

    public static RatVisual Create(Vector3 position)
    {
        GameObject root = new GameObject("Rat");
        root.transform.position = position;
        RatVisual ratVisual = root.AddComponent<RatVisual>();
        ratVisual.propertyBlock = new MaterialPropertyBlock();

        ratVisual.body = new GameObject("Body").transform;
        ratVisual.body.SetParent(root.transform, false);
        //Giant: about as long as a person is wide
        Renderer torso = AddPart(ratVisual.body, PrimitiveType.Capsule, new Vector3(0f, 0.4f, 0f), new Vector3(0.7f, 0.7f, 0.7f), Quaternion.Euler(90f, 0f, 0f), FurColor);
        Renderer head = AddPart(ratVisual.body, PrimitiveType.Sphere, new Vector3(0f, 0.45f, 0.75f), new Vector3(0.5f, 0.45f, 0.6f), Quaternion.identity, FurColor);
        AddPart(ratVisual.body, PrimitiveType.Sphere, new Vector3(-0.2f, 0.75f, 0.65f), new Vector3(0.25f, 0.25f, 0.08f), Quaternion.identity, SkinColor);
        AddPart(ratVisual.body, PrimitiveType.Sphere, new Vector3(0.2f, 0.75f, 0.65f), new Vector3(0.25f, 0.25f, 0.08f), Quaternion.identity, SkinColor);
        AddPart(ratVisual.body, PrimitiveType.Cylinder, new Vector3(0f, 0.25f, -1f), new Vector3(0.06f, 0.5f, 0.06f), Quaternion.Euler(80f, 0f, 0f), SkinColor);
        ratVisual.furRenderers = new[] { torso, head };
        return ratVisual;
    }

    public static GameObject CreateTrap(TrapType trapType, Vector3 position, float radius)
    {
        GameObject root = new GameObject(RatManager.GetTrapName(trapType));
        root.transform.position = position;
        if (trapType == TrapType.Glue)
        {
            AddPart(root.transform, PrimitiveType.Cylinder, new Vector3(0f, 0.01f, 0f), new Vector3(radius * 2f, 0.01f, radius * 2f), Quaternion.identity, new Color(0.95f, 0.85f, 0.2f));
        }
        else
        {
            AddPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 0.04f, 0f), new Vector3(0.5f, 0.06f, 0.8f), Quaternion.identity, new Color(0.7f, 0.5f, 0.3f));
            AddPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 0.1f, 0.1f), new Vector3(0.45f, 0.04f, 0.04f), Quaternion.identity, Color.gray);
            AddPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 0.09f, -0.25f), new Vector3(0.15f, 0.06f, 0.12f), Quaternion.identity, new Color(1f, 0.85f, 0.2f));
        }
        return root;
    }

    private static Renderer AddPart(Transform parent, PrimitiveType primitiveType, Vector3 localPosition, Vector3 localScale, Quaternion localRotation, Color color)
    {
        GameObject part = GameObject.CreatePrimitive(primitiveType);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = localScale;
        part.transform.localRotation = localRotation;

        Renderer partRenderer = part.GetComponent<Renderer>();
        MaterialPropertyBlock propertyBlock = new MaterialPropertyBlock();
        propertyBlock.SetColor(BaseColorId, color);
        partRenderer.SetPropertyBlock(propertyBlock);
        return partRenderer;
    }

    public void SetData(RatData data)
    {
        this.data = data;
    }

    private void Update()
    {
        Vector3 previousPosition = transform.position;
        transform.position = Vector3.Lerp(transform.position, data.position, 1f - Mathf.Exp(-12f * Time.deltaTime));

        Vector3 moveDirection = transform.position - previousPosition;
        moveDirection.y = 0f;
        if (moveDirection.sqrMagnitude > 0.00001f)
        {
            transform.forward = Vector3.Slerp(transform.forward, moveDirection.normalized, Time.deltaTime * 10f);
        }

        //Chewing on the cart: fast head bob
        body.localRotation = Quaternion.Euler(data.attacking ? Mathf.Sin(Time.time * 30f) * 12f : 0f, 0f, 0f);

        Color color = Color.Lerp(HurtColor, FurColor, data.healthPercent / 100f);
        if (data.slowed)
        {
            color = Color.Lerp(color, GluedColor, 0.6f);
        }
        propertyBlock.SetColor(BaseColorId, color);
        foreach (Renderer furRenderer in furRenderers)
        {
            furRenderer.SetPropertyBlock(propertyBlock);
        }
    }
}
