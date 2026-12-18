using MuConvert.chart;
using MuConvert.ogk;
using MuConvert.utils;
using Rationals;

namespace MuConvert.Tests.ogk;

public class OgkSliceTests
{
    [Fact]
    public void SliceFiltersSubclassDataByItsTimingSemantics()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        var lane = new Lane(LaneType.Red);
        lane.Points.Add(new OgkLanePoint(0, 0));
        lane.Points.Add(new OgkLanePoint(1, 1));
        lane.Points.Add(new OgkLanePoint(4, 4));
        lane.Points.Add(new OgkLanePoint(5, 5));
        chart.Lanes.Add(lane);
        var outsideLane = new Lane(LaneType.Blue);
        outsideLane.Points.Add(new OgkLanePoint(5, 0));
        outsideLane.Points.Add(new OgkLanePoint(6, 0));
        chart.Lanes.Add(outsideLane);
        chart.Notes.Add(new Tap { Lane = lane, Time = 2 });
        chart.Bullets.Add(new Bullet { Time = 0 });
        chart.Bullets.Add(new Bullet { Time = 2 });
        chart.Bullets.Add(new Bullet { Time = 6 });
        var beam = new Beam();
        beam.Points.Add(new BeamPoint(2, 0, 1));
        beam.Points.Add(new BeamPoint(new Rational(5, 2), 4, 1));
        chart.Bullets.Add(beam);
        var crossingBeam = new Beam();
        crossingBeam.Points.Add(new BeamPoint(0, 0, 1));
        crossingBeam.Points.Add(new BeamPoint(4, 4, 1));
        chart.Bullets.Add(crossingBeam);
        chart.EnemyList.Add((0, "WAVE1"));
        chart.EnemyList.Add((2, "WAVE2"));
        chart.EnemyList.Add((6, "BOSS"));
        var movement = new EnemyMovement();
        movement.Points.Add(new OgkLanePoint(0, 0));
        movement.Points.Add(new OgkLanePoint(1, 1));
        movement.Points.Add(new OgkLanePoint(4, 4));
        movement.Points.Add(new OgkLanePoint(5, 5));
        chart.EnemyMovements.Add(movement);

        var slice = chart.Slice(2, 3);

        var slicedLane = Assert.Single(slice.Lanes);
        Assert.Equal(new[] { new Rational(1), new Rational(4) }, slicedLane.Points.Select(p => p.Time));
        Assert.Same(slicedLane, Assert.IsType<Tap>(Assert.Single(slice.Notes)).Lane);
        Assert.NotSame(lane, slicedLane);
        var bullet = Assert.Single(slice.Bullets.OfType<Bullet>());
        Assert.Equal(new Rational(2), bullet.Time);
        var slicedBeam = Assert.Single(slice.Bullets.OfType<Beam>());
        Assert.Equal(new[] { new Rational(2), new Rational(5, 2) }, slicedBeam.Points.Select(p => p.Time));
        Assert.Equal(new[] { new Rational(0), new Rational(2) }, slice.EnemyList.Select(e => e.Time));
        Assert.Equal(new[] { "WAVE1", "WAVE2" }, slice.EnemyList.Select(e => e.Type));
        Assert.Equal(new[] { new Rational(1), new Rational(4) },
            Assert.Single(slice.EnemyMovements).Points.Select(p => p.Time));

        Assert.Equal(new[] { new Rational(0), new Rational(1), new Rational(4), new Rational(5) },
            lane.Points.Select(p => p.Time));
        Assert.Equal(3, chart.Bullets.OfType<Bullet>().Count());
        Assert.Equal(2, chart.Bullets.OfType<Beam>().Count());
        Assert.Equal(3, chart.EnemyList.Count);
        Assert.Equal(new Rational(6), chart.EnemyList[^1].Time);
    }

    [Fact]
    public void SliceRebasesWallBlocksAfterDroppingEarlierSegments()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        var wall = new Wall { Direction = Direction.L };
        wall.Points.Add(new OgkLanePoint(0, 0));
        wall.Points.Add(new OgkLanePoint(1, 1));
        wall.Points.Add(new OgkLanePoint(4, 4));
        wall.Points.Add(new OgkLanePoint(5, 5));
        wall.Blocks.Add(new Block(1, 2, 0, 0));
        chart.Lanes.Add(wall);

        var slice = chart.Slice(2, 3);

        var slicedWall = Assert.IsType<Wall>(Assert.Single(slice.Lanes));
        Assert.Equal(new[] { new Rational(1), new Rational(4) }, slicedWall.Points.Select(p => p.Time));
        Assert.Equal(new Rational(0), Assert.Single(slicedWall.Blocks).Start);
        Assert.Equal(new Rational(1), wall.Blocks[0].Start);
    }

    [Fact]
    public void SliceWithLeadInAcrossBpmChangeKeepsSubclassDataAligned()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.BpmList.Add(new BPM(1, 60));
        chart.BpmList.Add(new BPM(new Rational(5, 2), 180));
        var lane = new Lane(LaneType.Red);
        lane.Points.Add(new OgkLanePoint(2, 0));
        chart.Lanes.Add(lane);
        chart.Notes.Add(new Tap { Lane = lane, Time = 2 });
        chart.Bullets.Add(new Bullet { Time = 2 });
        var leadIn = new Rational(1, 4);

        var slice = chart.Slice(2, 3, leadIn);

        Assert.Equal(leadIn, Assert.Single(slice.Notes).Time);
        Assert.Equal(leadIn, Assert.Single(slice.Lanes).Time);
        Assert.Equal(leadIn, Assert.Single(slice.Bullets).Time);
        Assert.Equal(60m, slice.StartBpm);
        Assert.Equal(new[] { new BPM(0, 60), new BPM(new Rational(3, 4), 180) }, slice.BpmList);
        Assert.Equal(new[] { new BPM(0, 120), new BPM(1, 60), new BPM(new Rational(5, 2), 180) },
            chart.BpmList);
        Assert.Equal(new Rational(2), Assert.Single(chart.Notes).Time);
        Assert.Equal(new Rational(2), Assert.Single(chart.Lanes).Time);
        Assert.Equal(new Rational(2), Assert.Single(chart.Bullets).Time);
    }

    [Fact]
    public void SliceWithLeadInKeepsEnemyKeyframeActiveAtStart()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.EnemyList.Add((new Rational(1, 2), "WAVE1"));
        chart.EnemyList.Add((2, "WAVE2"));
        chart.EnemyList.Add((6, "BOSS"));

        var slice = chart.Slice(1, 3, 0);

        Assert.Equal(new[] { new Rational(0), new Rational(1) }, slice.EnemyList.Select(e => e.Time));
        Assert.Equal(new[] { "WAVE1", "WAVE2" }, slice.EnemyList.Select(e => e.Type));
        Assert.Equal(new Rational(1, 2), chart.EnemyList[0].Time);
    }

    [Fact]
    public void SliceWithLeadInClipsCrossingLaneAndEnemyMovementAtZero()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.MetList.Add(new MET(0, 4, 4));
        var lane = new Lane(LaneType.Red);
        lane.Points.Add(new OgkLanePoint(0, 0));
        lane.Points.Add(new OgkLanePoint(1, 1));
        lane.Points.Add(new OgkLanePoint(4, 4));
        lane.Points.Add(new OgkLanePoint(5, 5));
        chart.Lanes.Add(lane);
        chart.Notes.Add(new Tap { Lane = lane, Time = 2 });
        var movement = new EnemyMovement();
        movement.Points.Add(new OgkLanePoint(0, 0));
        movement.Points.Add(new OgkLanePoint(1, 1));
        movement.Points.Add(new OgkLanePoint(4, 4));
        movement.Points.Add(new OgkLanePoint(5, 5));
        chart.EnemyMovements.Add(movement);

        var slice = chart.Slice(2, 3, 0);

        var expectedPoints = new[] { new OgkLanePoint(0, 2), new OgkLanePoint(2, 4) };
        var slicedLane = Assert.Single(slice.Lanes);
        Assert.Equal(expectedPoints, slicedLane.Points);
        Assert.Equal(expectedPoints, Assert.Single(slice.EnemyMovements).Points);
        var note = Assert.IsType<Tap>(Assert.Single(slice.Notes));
        Assert.Equal(new Rational(0), note.Time);
        Assert.Same(slicedLane, note.Lane);

        var (generated, alerts) = new OgkrGenerator().Generate(slice);
        Assert.Empty(alerts);
        Assert.Contains("TAP\t", generated);
    }

    [Fact]
    public void ShiftNegativeClipsCrossingWallAndRebasesBlocks()
    {
        var chart = new OgkChart();
        chart.BpmList.Add(new BPM(0, 120));
        var wall = new Wall { Direction = Direction.L };
        wall.Points.Add(new OgkLanePoint(0, 0));
        wall.Points.Add(new OgkLanePoint(1, 10));
        wall.Points.Add(new OgkLanePoint(4, 40));
        wall.Points.Add(new OgkLanePoint(5, 50));
        wall.Blocks.Add(new Block(3, 2, 24, 24));
        wall.Blocks.Add(new Block(1, 3, 0, 30));
        wall.Blocks.Add(new Block(0, 1, 0, 0));
        chart.Lanes.Add(wall);

        chart.Shift(-2);

        var shiftedWall = Assert.IsType<Wall>(Assert.Single(chart.Lanes));
        Assert.Equal(new[]
        {
            new OgkLanePoint(0, 20),
            new OgkLanePoint(2, 40),
            new OgkLanePoint(3, 50),
        }, shiftedWall.Points);
        Assert.Equal(new[]
        {
            new Block(1, 2, 24, 24),
            new Block(0, 2, 10, 30),
        }, shiftedWall.Blocks);
    }
}
