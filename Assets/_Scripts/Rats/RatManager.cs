using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public enum TrapType : byte
{
    Mousetrap, //kills the first rat that steps on it, then it's gone
    Glue       //slows every rat that crosses it, lasts until dawn
}

//Server-authoritative night defense: giant hungry rats come in waves and chew on the cart.
//Same pattern as CustomerManager: the server simulates, mirrors compact snapshots into NetworkLists,
//and every client draws local-only primitive visuals, so no rat or trap prefab needs to be network-registered.
public class RatManager : NetworkBehaviour, IWeaponTarget
{
    //---------------SINGLETON NETCODE-----------------
    public static RatManager Instance { get; private set; }

    //---------------EVENTS-----------------
    //Every client
    public event EventHandler OnWaveStarted;
    //Local player only: why their trap was not placed
    public event Action<string> OnTrapPlaceFailed;

    //---------------FIELDS-----------------
    [Header("Scene")]
    [Tooltip("Where the rats come from (the setup reuses the customer spawn points)")]
    [SerializeField] private Transform[] spawnPoints;

    [Header("Rat")]
    [SerializeField] private float ratHealth = 60f;
    [SerializeField] private float ratSpeed = 2f;
    [Tooltip("Cart damage per second of each rat chewing on it (cart has 100)")]
    [SerializeField] private float ratCartDps = 1.5f;
    [Tooltip("How far from the cart surface rats stop, so they don't clip into the truck")]
    [SerializeField] private float attackStandOff = 0.5f;
    [SerializeField] private int maxRats = 40;

    [Header("Waves")]
    [SerializeField] private int wavesPerNight = 3;
    [Tooltip("Seconds after dusk before the first wave, so the leftovers summary can be read")]
    [SerializeField] private float firstWaveDelay = 8f;
    [SerializeField] private float waveInterval = 20f;
    [SerializeField] private int ratsPerWaveFirstNight = 3;
    [Tooltip("Extra rats per wave for every night survived")]
    [SerializeField] private int extraRatsPerWavePerNight = 2;
    [Tooltip("Extra rats tonight for each food thrown in the trash during the day (spread over the waves)")]
    [SerializeField, Min(0f)] private float ratsPerTrashedFood = 0.5f;

    [Header("Traps")]
    [SerializeField] private int mousetrapCost = 5;
    [SerializeField] private int glueCost = 5;
    [SerializeField] private float mousetrapRadius = 0.7f;
    [SerializeField] private float glueRadius = 1.1f;
    [SerializeField, Range(0.05f, 1f)] private float glueSpeedMultiplier = 0.3f;
    [SerializeField] private float glueSlowDuration = 3f;
    [Tooltip("Traps are dropped this far in front of the player")]
    [SerializeField] private float trapPlaceDistance = 1.2f;
    [SerializeField] private int maxTraps = 30;

    //---------------NETWORK VARIABLES-----------------
    private NetworkList<RatData> ratNetworkList;
    //Changes rarely (place / snap / dawn), so the server edits it directly like CustomerManager's dishes
    private NetworkList<TrapData> trapNetworkList;
    private NetworkVariable<int> wave = new NetworkVariable<int>(0);

    //---------------PRIVATE VARIABLES-----------------
    private class ServerRat
    {
        public ushort id;
        public Vector3 position;
        public float health;
        public float slowTimer;
        public float stunTimer;
        public Vector3 knockback;
        public bool attacking;
    }

    private readonly List<ServerRat> serverRatList = new List<ServerRat>();
    private ushort nextRatId;
    private ushort nextTrapId;
    private float nightTimer;
    private float syncTimer;
    private const float SYNC_INTERVAL = 0.1f;
    private const float KNOCKBACK_STUN = 0.2f;
    //Rats attack the closest point of any collider under this tag, so a bigger truck just needs tagged colliders
    private const string FOOD_TRUCK_TAG = "FoodTruck";
    private readonly List<Collider> cartColliderList = new List<Collider>();

    private readonly Dictionary<ushort, RatVisual> ratVisualDictionary = new Dictionary<ushort, RatVisual>();
    private readonly Dictionary<ushort, GameObject> trapVisualDictionary = new Dictionary<ushort, GameObject>();
    private readonly HashSet<ushort> seenIdSet = new HashSet<ushort>();
    private readonly List<ushort> staleIdList = new List<ushort>();

    //---------------UNITY METHODS-----------------
    private void Awake()
    {
        Instance = this;
        ratNetworkList = new NetworkList<RatData>();
        trapNetworkList = new NetworkList<TrapData>();
    }

    private void Start()
    {
        if (GetComponentInParent<NetworkObject>() == null)
        {
            Debug.LogError("RatManager needs a NetworkObject or it never spawns (no rats). Run 'Murder King/Configurar POC do Rush'.", this);
        }
        GameInput.Instance.OnPlaceTrapAction += GameInput_OnPlaceTrapAction;
    }

    public override void OnNetworkSpawn()
    {
        wave.OnValueChanged += (previousValue, newValue) =>
        {
            if (newValue > 0)
            {
                OnWaveStarted?.Invoke(this, EventArgs.Empty);
            }
        };

        if (IsServer)
        {
            GameManager.Instance.OnDayNightChanged += GameManager_OnDayNightChanged;
            CollectCartColliders();
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && GameManager.Instance != null)
        {
            GameManager.Instance.OnDayNightChanged -= GameManager_OnDayNightChanged;
        }
    }

    public override void OnDestroy()
    {
        if (GameInput.Instance != null)
        {
            GameInput.Instance.OnPlaceTrapAction -= GameInput_OnPlaceTrapAction;
        }
        foreach (RatVisual ratVisual in ratVisualDictionary.Values)
        {
            if (ratVisual != null) Destroy(ratVisual.gameObject);
        }
        foreach (GameObject trapVisual in trapVisualDictionary.Values)
        {
            if (trapVisual != null) Destroy(trapVisual);
        }
        base.OnDestroy();
    }

    //shortcut: collected once at spawn, re-run this if truck parts are added/enabled mid-match
    private void CollectCartColliders()
    {
        cartColliderList.Clear();
        foreach (GameObject cartPart in GameObject.FindGameObjectsWithTag(FOOD_TRUCK_TAG))
        {
            foreach (Collider collider in cartPart.GetComponents<Collider>())
            {
                //ClosestPoint only supports Box/Sphere/Capsule and convex Mesh colliders
                if (collider is MeshCollider meshCollider && !meshCollider.convex)
                {
                    Debug.LogWarning($"{cartPart.name}: non-convex MeshCollider ignored for rat attacks", cartPart);
                    continue;
                }
                cartColliderList.Add(collider);
            }
        }
    }

    //Dusk: a new night of waves. Dawn: the surviving rats run away and the glue dries out (mousetraps stay armed)
    private void GameManager_OnDayNightChanged(object sender, EventArgs e)
    {
        if (GameManager.Instance.IsNight())
        {
            nightTimer = 0f;
            wave.Value = 0;
            return;
        }

        serverRatList.Clear();
        ratNetworkList.Clear();
        for (int i = trapNetworkList.Count - 1; i >= 0; i--)
        {
            if (trapNetworkList[i].Type == TrapType.Glue)
            {
                trapNetworkList.RemoveAt(i);
            }
        }
    }

    private void Update()
    {
        if (IsServer && GameManager.Instance.IsGamePlaying() && GameManager.Instance.IsNight())
        {
            float deltaTime = Time.deltaTime;
            HandleWaves(deltaTime);
            SimulateRats(deltaTime);

            syncTimer -= deltaTime;
            if (syncTimer <= 0f)
            {
                syncTimer = SYNC_INTERVAL;
                SyncNetworkList();
            }
        }

        UpdateVisuals();
    }

    //---------------WAVES-----------------
    private void HandleWaves(float deltaTime)
    {
        nightTimer += deltaTime;
        if (wave.Value >= wavesPerNight || nightTimer < firstWaveDelay + wave.Value * waveInterval)
        {
            return;
        }

        wave.Value++;
        //Integer share of the trash rats, so the waves add up to exactly the total
        int trashRats = GetExtraRatsForTrash(RushEconomy.Instance.GetFoodTrashedLastDay());
        int ratCount = GetRatsPerWave(GameManager.Instance.GetDayNumber())
            + trashRats * wave.Value / wavesPerNight - trashRats * (wave.Value - 1) / wavesPerNight;
        for (int i = 0; i < ratCount; i++)
        {
            SpawnRat();
        }
    }

    public int GetRatsPerWave(int night)
    {
        return ratsPerWaveFirstNight + extraRatsPerWavePerNight * (night - 1);
    }

    public int GetExtraRatsForTrash(int foodTrashed)
    {
        return Mathf.CeilToInt(foodTrashed * ratsPerTrashedFood);
    }

    private void SpawnRat()
    {
        if (serverRatList.Count >= maxRats || spawnPoints.Length == 0)
        {
            return;
        }

        Vector2 offset = UnityEngine.Random.insideUnitCircle * 2f;
        Vector3 position = spawnPoints[UnityEngine.Random.Range(0, spawnPoints.Length)].position + new Vector3(offset.x, 0f, offset.y);
        ServerRat rat = new ServerRat
        {
            id = nextRatId++,
            position = position,
            health = ratHealth,
        };
        serverRatList.Add(rat);
        ratNetworkList.Add(ToData(rat));
    }

    //---------------SIMULATION-----------------
    private void SimulateRats(float deltaTime)
    {
        for (int i = serverRatList.Count - 1; i >= 0; i--)
        {
            ServerRat rat = serverRatList[i];

            if (CheckTraps(rat))
            {
                RemoveRatAt(i);
                continue;
            }

            Vector3 target = GetAttackPosition(rat.position);
            if (rat.stunTimer > 0f)
            {
                rat.stunTimer -= deltaTime;
            }
            else
            {
                float speed = ratSpeed * (rat.slowTimer > 0f ? glueSpeedMultiplier : 1f);
                rat.position = Vector3.MoveTowards(rat.position, target, speed * deltaTime);
            }
            rat.slowTimer -= deltaTime;
            rat.position += rat.knockback * deltaTime;
            rat.knockback *= Mathf.Exp(-6f * deltaTime);
            rat.position.y = target.y;

            rat.attacking = FlatDistance(rat.position, target) < 0.3f && rat.stunTimer <= 0f;
            if (rat.attacking)
            {
                CartHealth.Instance.TakeDamage(ratCartDps * deltaTime);
            }
        }

        SeparateRats();
    }

    //True when a mousetrap got the rat (the trap is consumed). Glue just refreshes the slow
    private bool CheckTraps(ServerRat rat)
    {
        for (int t = 0; t < trapNetworkList.Count; t++)
        {
            TrapData trap = trapNetworkList[t];
            float distance = FlatDistance(rat.position, trap.position);
            if (trap.Type == TrapType.Glue && distance < glueRadius)
            {
                rat.slowTimer = glueSlowDuration;
            }
            else if (trap.Type == TrapType.Mousetrap && distance < mousetrapRadius)
            {
                trapNetworkList.RemoveAt(t);
                return true;
            }
        }
        return false;
    }

    //Each rat goes for the side of the truck closest to it, so the pack surrounds it
    private Vector3 GetAttackPosition(Vector3 ratPosition)
    {
        Vector3 cartPosition = CartHealth.Instance.transform.position;
        Vector3 closestPoint = cartPosition;
        float closestDistance = float.MaxValue;
        foreach (Collider cartCollider in cartColliderList)
        {
            if (cartCollider == null || !cartCollider.enabled)
            {
                continue;
            }
            Vector3 point = cartCollider.ClosestPoint(ratPosition);
            float distance = FlatDistance(point, ratPosition);
            if (distance < closestDistance)
            {
                closestDistance = distance;
                closestPoint = point;
            }
        }

        if (closestDistance < float.MaxValue)
        {
            Vector3 away = ratPosition - closestPoint;
            away.y = 0f;
            if (away.sqrMagnitude > 0.0001f)
            {
                closestPoint += away.normalized * attackStandOff;
            }
        }
        //No tagged colliders: fall back to the cart object itself
        closestPoint.y = ratPosition.y;
        return closestPoint;
    }

    private void SeparateRats()
    {
        const float minDistance = 0.8f;
        for (int i = 0; i < serverRatList.Count; i++)
        {
            for (int j = i + 1; j < serverRatList.Count; j++)
            {
                ServerRat a = serverRatList[i];
                ServerRat b = serverRatList[j];
                Vector3 delta = b.position - a.position;
                delta.y = 0f;
                float distance = delta.magnitude;
                if (distance < minDistance && distance > 0.0001f)
                {
                    Vector3 push = delta / distance * ((minDistance - distance) * 0.5f);
                    a.position -= push;
                    b.position += push;
                }
            }
        }
    }

    private void RemoveRatAt(int index)
    {
        serverRatList.RemoveAt(index);
        ratNetworkList.RemoveAt(index);
    }

    private void SyncNetworkList()
    {
        for (int i = 0; i < serverRatList.Count; i++)
        {
            RatData ratData = ToData(serverRatList[i]);
            if (!ratNetworkList[i].Equals(ratData))
            {
                ratNetworkList[i] = ratData;
            }
        }
    }

    private RatData ToData(ServerRat rat)
    {
        return new RatData
        {
            id = rat.id,
            //Rounded so tiny jitter doesn't mark the element dirty every sync
            position = new Vector3(Mathf.Round(rat.position.x * 50f) / 50f, rat.position.y, Mathf.Round(rat.position.z * 50f) / 50f),
            healthPercent = (byte)Mathf.Clamp(Mathf.RoundToInt(rat.health / ratHealth * 100f), 0, 100),
            slowed = rat.slowTimer > 0f,
            attacking = rat.attacking,
        };
    }

    //---------------WEAPONS (IWeaponTarget)-----------------
    //Server only. Every rat inside the cone is pushed back and takes damage; returns how many were hit
    public int ApplyConeBlast(Vector3 origin, Vector3 direction, float range, float halfAngle, float knockbackForce, float damage)
    {
        direction.y = 0f;
        direction.Normalize();
        int hitCount = 0;

        //Backwards because dead rats are removed
        for (int i = serverRatList.Count - 1; i >= 0; i--)
        {
            ServerRat rat = serverRatList[i];
            Vector3 toRat = rat.position - origin;
            toRat.y = 0f;
            float distance = toRat.magnitude;
            if (distance > range || (distance > 0.6f && Vector3.Angle(direction, toRat) > halfAngle))
            {
                continue;
            }

            hitCount++;
            rat.health -= damage;
            if (rat.health <= 0f)
            {
                RemoveRatAt(i);
                continue;
            }

            float falloff = 1f - distance / range * 0.6f;
            Vector3 pushDirection = distance > 0.01f ? toRat / distance : direction;
            rat.knockback += pushDirection * knockbackForce * falloff;
            rat.stunTimer = KNOCKBACK_STUN;
        }
        return hitCount;
    }

    //---------------TRAPS-----------------
    private void GameInput_OnPlaceTrapAction(TrapType trapType)
    {
        if (IsSpawned && GameManager.Instance.IsGamePlaying())
        {
            PlaceTrapServerRpc(trapType);
        }
    }

    //The position comes from the sender's own player on the server, never from the client
    [Rpc(SendTo.Server)]
    private void PlaceTrapServerRpc(TrapType trapType, RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        if (!NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out NetworkClient client) || client.PlayerObject == null)
        {
            return;
        }
        if (trapNetworkList.Count >= maxTraps)
        {
            TrapPlaceFailedClientRpc(clientId, $"Limite de {maxTraps} armadilhas no chão");
            return;
        }

        int cost = GetTrapCost(trapType);
        if (!RushEconomy.Instance.TrySpend(cost))
        {
            TrapPlaceFailedClientRpc(clientId, $"Sem dinheiro: {GetTrapName(trapType)} custa ${cost}");
            return;
        }

        Transform playerTransform = client.PlayerObject.transform;
        Vector3 forward = playerTransform.forward;
        forward.y = 0f;
        trapNetworkList.Add(new TrapData
        {
            id = nextTrapId++,
            position = playerTransform.position + forward.normalized * trapPlaceDistance,
            type = (byte)trapType,
        });
    }

    //shortcut: sent to everyone and filtered locally, it's rare and tiny
    [Rpc(SendTo.ClientsAndHost)]
    private void TrapPlaceFailedClientRpc(ulong clientId, string reason)
    {
        if (clientId == NetworkManager.Singleton.LocalClientId)
        {
            OnTrapPlaceFailed?.Invoke(reason);
        }
    }

    //---------------VISUALS (every client)-----------------
    private void UpdateVisuals()
    {
        if (!IsSpawned)
        {
            return;
        }

        seenIdSet.Clear();
        foreach (RatData ratData in ratNetworkList)
        {
            seenIdSet.Add(ratData.id);
            if (!ratVisualDictionary.TryGetValue(ratData.id, out RatVisual ratVisual))
            {
                ratVisual = RatVisual.Create(ratData.position);
                ratVisualDictionary.Add(ratData.id, ratVisual);
            }
            ratVisual.SetData(ratData);
        }
        RemoveStale(ratVisualDictionary, ratVisual => Destroy(ratVisual.gameObject));

        seenIdSet.Clear();
        foreach (TrapData trapData in trapNetworkList)
        {
            seenIdSet.Add(trapData.id);
            if (!trapVisualDictionary.ContainsKey(trapData.id))
            {
                trapVisualDictionary.Add(trapData.id, RatVisual.CreateTrap(trapData.Type, trapData.position, trapData.Type == TrapType.Glue ? glueRadius : mousetrapRadius));
            }
        }
        RemoveStale(trapVisualDictionary, Destroy);
    }

    private void RemoveStale<T>(Dictionary<ushort, T> visualDictionary, Action<T> destroy)
    {
        staleIdList.Clear();
        foreach (ushort id in visualDictionary.Keys)
        {
            if (!seenIdSet.Contains(id))
            {
                staleIdList.Add(id);
            }
        }
        foreach (ushort id in staleIdList)
        {
            destroy(visualDictionary[id]);
            visualDictionary.Remove(id);
        }
    }

    //---------------PUBLIC API-----------------
    public int GetTrapCost(TrapType trapType)
    {
        return trapType == TrapType.Mousetrap ? mousetrapCost : glueCost;
    }

    public static string GetTrapName(TrapType trapType)
    {
        return trapType == TrapType.Mousetrap ? "Ratoeira" : "Cola";
    }

    public int GetRatCount()
    {
        return ratNetworkList.Count;
    }

    public int GetWave()
    {
        return wave.Value;
    }

    public int GetWavesPerNight()
    {
        return wavesPerNight;
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }
}
