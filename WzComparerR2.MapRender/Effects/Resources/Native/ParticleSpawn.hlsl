struct ParticleLife
{
    float endTime, beginTime;
    uint state, id;
    float2 position, scale;
    float rotation, frame;
    uint color;
};

struct SpawnPlan
{
    uint nextSlot, nextId, startSlot, count;
    uint startId, normalEndId, lastSlot, eventFirstId;
    uint eventCount;
    float timeStep;
    uint stamp, padding;
};

cbuffer SpawnSettings : register(b0)
{
    uint particleCount, childrenPerGroup;
    float time, phase;
};

StructuredBuffer<SpawnPlan> Plans : register(t13);
RWStructuredBuffer<ParticleLife> Particles : register(u0);
RWStructuredBuffer<SpawnPlan> MutablePlans : register(u1);
StructuredBuffer<uint> SourceCounts : register(t12);

cbuffer PlanningSettings : register(b1)
{
    uint capacity, normalGroups, distanceGroups, groupSize;
    uint sourceSlot, sourceCapacity, emitting;
    float rate;
};

[numthreads(1, 1, 1)]
void Plan()
{
    SpawnPlan previous = MutablePlans[0];
    uint stamp = 0, events = 0;
    if (sourceSlot < 4)
    {
        stamp = SourceCounts[4];
        if (emitting != 0 && stamp != previous.stamp)
        {
            events = min(SourceCounts[sourceSlot], sourceCapacity);
        }
    }
    uint total = (normalGroups + distanceGroups + events) * groupSize;
    uint skipped = capacity != 0 && total > capacity ? total - capacity : 0;
    SpawnPlan result = (SpawnPlan)0;
    result.nextSlot = capacity != 0 ? (previous.nextSlot + total) % capacity : previous.nextSlot;
    result.nextId = previous.nextId + total;
    result.startSlot = capacity != 0 ? (previous.nextSlot + skipped) % capacity : 0;
    result.count = capacity != 0 ? min(capacity, total) : total;
    result.startId = previous.nextId + skipped;
    result.normalEndId = previous.nextId + normalGroups * groupSize;
    result.lastSlot = capacity != 0 ? (result.nextSlot == 0 ? capacity : result.nextSlot) - 1 : 0;
    result.eventFirstId = previous.nextId + (normalGroups + distanceGroups) * groupSize;
    result.eventCount = events;
    result.timeStep = rate > 0 ? 1 / rate : 0;
    result.stamp = stamp;
    MutablePlans[0] = result;
}

[numthreads(256, 1, 1)]
void Main(uint3 thread : SV_DispatchThreadID)
{
    SpawnPlan plan = Plans[0];
    if (thread.x >= plan.count || particleCount == 0)
    {
        return;
    }
    uint slot = (plan.startSlot + thread.x) % particleCount;
    uint id = plan.startId + thread.x;
    float birth = time;
    if (id < plan.normalEndId)
    {
        uint age = (plan.normalEndId - 1 - id) / max(1u, childrenPerGroup);
        birth = time - phase - age * plan.timeStep;
    }
    Particles[slot].endTime = birth;
    Particles[slot].beginTime = birth;
    Particles[slot].state = 1;
    Particles[slot].id = id;
}
