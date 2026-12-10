"""Single-only leg IK: singularity, reach, model seeds and worker isolation."""
import copy, math, tempfile, unittest
from pathlib import Path
from anim_batch_mod import processor as p, single_skeleton as single
from anim_batch_mod.archive import TocEntry
from anim_batch_mod.batch import BatchJob, build_batch_entries, unit_context_signature
from anim_batch_mod.constants import ANIMATION_TYPE_ID
from anim_batch_mod.formats import AnimationBoneState, AnimationData, AnimationEntry, BonesData, LocalTransform, UnitData
from anim_batch_mod.math3d import quat_multiply, quat_rotate
class FakeResourceIndex:
    """Small in-memory animation index; keep the runtime regression self-contained."""
    def __init__(self, entries, unit_entries):
        self.entries = entries
    def resolve(self, file_id, type_id):
        entry = self.entries[file_id]
        if entry.type_id != type_id:
            raise LookupError('Wrong fixture resource type')
        return 'package', entry


Q=[0.,0.,0.,1.]
def angle(a,b):
 d=abs(sum(x*y for x,y in zip(a,b)))/math.sqrt(sum(x*x for x in a)*sum(x*x for x in b))
 return math.degrees(2*math.acos(min(1.,d)))
def knee_q(a):return [0.,0.,math.sin(-a/2),math.cos(a/2)]
def chain(a=0.,size=1.):
 return [p.WorldTransform([0.,0.,0.],Q[:],[1.,1.,1.]),p.WorldTransform([.4*size,0.,0.],knee_q(a),[1.,1.,1.]),p.WorldTransform([.4*size,0.,0.],Q[:],[1.,1.,1.])]
def fixture():
 b=BonesData(['boss','r_thigh','r_knee','r_foot'],[1,2,3,4])
 u=UnitData(0,0,[LocalTransform([0,0,0],Q[:],[1,1,1]),LocalTransform([0,0,0],Q[:],[1,1,1]),LocalTransform([.4,0,0],knee_q(.1),[1,1,1]),LocalTransform([.4,0,0],Q[:],[1,1,1])],[None,0,1,2],b.hashes[:])
 a=AnimationData(initial_bone_states=[AnimationBoneState(list(t.position),list(t.rotation),list(t.scale)) for t in u.transforms],animation_length=.1,entries=[AnimationEntry(type=0,subtype=5,bone=2,time=100.,data2=knee_q(.00001))])
 c=p.ModConfig({},required_bone='boss',ik_chains={'r_foot':p.IKChainConfig(['r_thigh','r_knee'])},leg_ik_bind_axes=p.derive_leg_bind_axes(u,b,{'r_foot':p.IKChainConfig(['r_thigh','r_knee'])}))
 return u,b,a,c

class SingleLegSolverTests(unittest.TestCase):
 def solve(self,a,target,state=None,size=1.,dt=1/30):
  local=chain(a,size);p._apply_stable_leg_ik(local,[None,0,1],0,1,2,target,Q,state={} if state is None else state,bind_axis=[0,0,-1],delta_time=dt)
  world=p._calculate_world_transforms(local,[None,0,1]);self.assertAlmostEqual(p._distance(world[0].position,world[1].position),.4*size,places=7);self.assertAlmostEqual(p._distance(world[1].position,world[2].position),.4*size,places=7);self.assertLess(angle(world[2].rotation,Q),.001)
  self.assertTrue(all(math.isfinite(v) for t in local for v in t.position+t.rotation+t.scale));return local,world
 def test_target_crossing_straight_leg_axis_no_longer_flips_knee(self):
  state={};a,wa=self.solve(0.,[.75,-.0001,0],state);b,wb=self.solve(0.,[.75,.0001,0],state)
  self.assertLess(angle(a[1].rotation,b[1].rotation),.001);self.assertLess(p._distance(wa[1].position,wb[1].position),.0002)
 def test_initial_straight_frame_uses_bind_plane_without_history(self):
  a,_=self.solve(0.,[.75,-.0001,0]);b,_=self.solve(0.,[.75,.0001,0]);self.assertLess(angle(a[1].rotation,b[1].rotation),.001)
 def test_near_straight_source_sign_change_keeps_continuous_hemisphere(self):
  state={};a,_=self.solve(.000001,[.75,.001,0],state);b,_=self.solve(-.000001,[.75,.001,0],state);self.assertLess(angle(a[1].rotation,b[1].rotation),.001)
 def test_tiny_bend_plane_orbit_does_not_accumulate_hinge_roll(self):
  state={};last=None;maximum=0.
  # Slowly rotating tiny geometry stays within each previous hemisphere.
  # Sign-only stabilization used to accept the complete half-turn.
  for k in range(25):
   theta=k*math.pi/24;local=chain(0.);a=.005
   local[1].rotation=[0.,-math.sin(theta)*math.sin(a/2),-math.cos(theta)*math.sin(a/2),math.cos(a/2)]
   p._apply_stable_leg_ik(local,[None,0,1],0,1,2,[.75,.001,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
   if last is not None:maximum=max(maximum,angle(last,local[1].rotation))
   last=local[1].rotation[:]
   self.assertLess(p._distance(state['hinge_normal'],[0,0,-1]),1e-7)
  self.assertLess(maximum,1.)
 def test_geometry_trust_starts_continuously_at_three_degrees(self):
  state={};self.solve(.001,[.75,.001,0],state)
  result=[]
  for degrees in (2.999,3.001):
   local=chain(0.);a=math.radians(degrees)
   local[1].rotation=[0.,-math.sin(a/2),0.,math.cos(a/2)]
   p._apply_stable_leg_ik(local,[None,0,1],0,1,2,[.75,.001,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
   result.append(local[1].rotation[:])
  self.assertLess(angle(*result),.01)
 def test_reliable_bent_leg_retains_source_plane(self):
  a,wa=self.solve(.5,[.7,.05,0]);b,wb=self.solve(-.5,[.7,.05,0]);self.assertGreater(p._distance(wa[1].position,wb[1].position),.1)
 def test_reliable_bent_leg_plane_is_not_globally_rate_limited(self):
  state={};base=chain(.5)
  p._apply_stable_leg_ik(base,[None,0,1],0,1,2,[.7,0,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  twist=[math.sin(math.pi/4),0,0,math.cos(math.pi/4)];local=chain(.5);local[0].rotation=twist
  fresh=copy.deepcopy(local)
  p._apply_stable_leg_ik(local,[None,0,1],0,1,2,[.7,0,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  p._apply_stable_leg_ik(fresh,[None,0,1],0,1,2,[.7,0,0],Q,state={},bind_axis=[0,0,-1],delta_time=1/30)
  for a,b in zip(local,fresh):self.assertLess(angle(a.rotation,b.rotation),.001)
 def test_soft_reach_does_not_move_interior_foot_target(self):
  _,w=self.solve(.2,[.75,.001,0]);self.assertLess(p._distance(w[2].position,[.75,.001,0]),1e-7)
 def test_soft_reach_keeps_flexion_at_maximum_extension(self):
  local,w=self.solve(.2,[.8,0,0]);self.assertGreater(angle(local[1].rotation,Q),5.);self.assertLess(.8-w[2].position[0],.8*p.LEG_IK_SOFT_RATIO)
 def test_soft_reach_is_continuous_on_both_sides_of_threshold(self):
  x=.8-.8*p.LEG_IK_SOFT_RATIO-1e-7;a,_=self.solve(.1,[x-1e-7,0,0]);b,_=self.solve(.1,[x+1e-7,0,0]);self.assertLess(angle(a[1].rotation,b[1].rotation),.002)
 def test_soft_reach_is_continuous_across_old_hard_limit(self):
  a,_=self.solve(.1,[.8-.000001,0,0]);b,_=self.solve(.1,[.8+.000001,0,0]);self.assertLess(angle(a[1].rotation,b[1].rotation),.01)
 def test_unreachable_and_zero_distance_targets_remain_finite(self):
  for target in ([2.,0,0],[0.,0,0],[-2.,0,0]):self.solve(.2,target)
 def test_relative_soft_reach_scales_with_model_lengths(self):
  a,wa=self.solve(.1,[.8,0,0]);b,wb=self.solve(.1,[.16,0,0],size=.2);self.assertLess(angle(a[1].rotation,b[1].rotation),.01);self.assertAlmostEqual(wa[2].position[0]*.2,wb[2].position[0],places=6)
 def test_parent_rotation_transports_history_in_parent_coordinates(self):
  state={};base=chain(.01);local=[p.WorldTransform([0,0,0],Q[:],[1,1,1])]+base
  p._apply_stable_leg_ik(local,[None,0,1,2],1,2,3,[.75,.001,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  old=copy.deepcopy(local);turn=[0,0,1,0];local=[p.WorldTransform([0,0,0],turn,[1,1,1])]+chain(.01)
  p._apply_stable_leg_ik(local,[None,0,1,2],1,2,3,quat_rotate(turn,[.75,.001,0]),turn,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  self.assertLess(angle(old[2].rotation,local[2].rotation),.001)
 def test_periodic_straight_crossings_keep_loop_end_pose(self):
  state={};first=last=None
  for i in range(61):
   a=.02*math.sin(i*math.tau/60);local,_=self.solve(a,[.75,.001*math.cos(i*math.tau/60),0],state)
   if i==0:first=local
   last=local
  self.assertLess(angle(first[0].rotation,last[0].rotation),.001);self.assertLess(angle(first[1].rotation,last[1].rotation),.001)

class SingleLegContinuityBoundaryTests(unittest.TestCase):
 def test_same_history_and_target_has_no_fifteen_degree_budget_jump(self):
  state={};base=chain(.5)
  p._apply_stable_leg_ik(base,[None,0,1],0,1,2,[.79,0,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  cases=[]
  for degrees in (14.999,15.001):
   local=chain(math.radians(degrees));local[0].rotation=[math.sin(math.pi/4),0,0,math.cos(math.pi/4)]
   p._apply_stable_leg_ik(local,[None,0,1],0,1,2,[.79,0,0],Q,state=copy.deepcopy(state),bind_axis=[0,0,-1],delta_time=1/30)
   cases.append((local,p._calculate_world_transforms(local,[None,0,1])))
  self.assertLess(angle(cases[0][0][0].rotation,cases[1][0][0].rotation),.01)
  self.assertLess(p._distance(cases[0][1][1].position,cases[1][1][1].position),1e-5)
  self.assertLess(p._distance(cases[0][1][2].position,cases[1][1][2].position),1e-7)
 def test_bent_input_with_straight_solved_leg_keeps_real_sample_budget(self):
  state={};local=chain(math.radians(45))
  p._apply_stable_leg_ik(local,[None,0,1],0,1,2,[.84,0,0],Q,state=state,bind_axis=[0,0,-1],delta_time=1/30)
  dt,input_flex,solved_flex=state['leg_continuity']
  self.assertGreater(math.degrees(input_flex),40.)
  self.assertLess(math.degrees(solved_flex),15.)
  self.assertAlmostEqual(dt,1/30,places=12)
  world=p._calculate_world_transforms(local,[None,0,1]);a=p.vec_sub(world[1].position,world[0].position);b=p.vec_sub(world[2].position,world[1].position)
  cosine=sum(x*y for x,y in zip(a,b))/(p._distance(a,[0,0,0])*p._distance(b,[0,0,0]))
  self.assertAlmostEqual(math.acos(max(-1.,min(1.,cosine))),solved_flex,places=7)
 def test_budget_is_continuous_at_input_and_output_release_boundaries(self):
  def distance(degrees):return math.sqrt(.4**2+.3**2+2*.4*.3*math.cos(math.radians(degrees)))
  for threshold in (15.,30.):
   cases=[p._leg_continuity_budget(math.cos(math.radians(d)),.4,.3,distance(60),1/30)[0] for d in (threshold-.001,threshold+.001)]
   self.assertLess(abs(cases[0]-cases[1]),1e-7)
   cases=[p._leg_continuity_budget(math.cos(math.radians(60)),.4,.3,distance(d),1/30)[0] for d in (threshold-.001,threshold+.001)]
   self.assertLess(abs(cases[0]-cases[1]),1e-7)
 def test_budget_release_is_monotonic_and_never_global_when_bent(self):
  budgets=[]
  for d in range(61):
   length=math.sqrt(.4**2+.4**2+2*.4*.4*math.cos(math.radians(d)))
   budgets.append(p._leg_continuity_budget(math.cos(math.radians(d)),.4,.4,length,1/30)[0])
  self.assertEqual(budgets[:16],[1/30]*16)
  self.assertTrue(all(a<=b+1e-12 for a,b in zip(budgets,budgets[1:])))
  self.assertTrue(all(abs(x-.5)<1e-12 for x in budgets[30:]))
 def test_default_two_bone_solver_does_not_use_leg_policy(self):
  from unittest.mock import patch
  local=chain(.1)
  with patch.object(p,'_leg_continuity_budget',side_effect=AssertionError('changed legacy or arms')):
   p._apply_two_bone_ik(local,[None,0,1],0,1,2,[.75,0,0],Q)

class SingleLegRoutingTests(unittest.TestCase):
 def test_bind_axis_is_derived_from_each_model_frame(self):
  u,b,a,c=fixture();axis=c.leg_ik_bind_axes['r_foot'];self.assertLess(angle([*axis,0.],[0,0,-1,0]),.001)
  v=copy.deepcopy(u);v.transforms[2].rotation=[0.,math.sin(.1/2),0.,math.cos(.1/2)];other=p.derive_leg_bind_axes(v,b,c.ik_chains)['r_foot'];self.assertLess(abs(sum(x*y for x,y in zip(axis,other))),.01)
 def test_effective_model_axes_round_trip_without_root_config_edits(self):
  u,b,a,c=fixture()
  with tempfile.TemporaryDirectory() as t:
   path=Path(t)/'single-config.toml';single._write_effective_config(path,c,{});read=p.ModConfig.load(path);self.assertEqual(read.leg_ik_bind_axes,c.leg_ik_bind_axes)
 def test_invalid_axis_tables_are_rejected(self):
  for axes in ({'r_hand':[0,0,1]},{'r_foot':[0,0,0]},{'r_foot':[0,0,float('nan')]},{'r_foot':[0,1]}):
   with self.assertRaises(ValueError):p.ModConfig({},leg_ik_bind_axes=axes)
 def test_single_opt_in_requires_model_bind_axis(self):
  u,b,a,c=fixture();c.leg_ik_bind_axes={}
  with self.assertRaisesRegex(ValueError,'actual bind axis'):p.modify_animation_with_world_compensation(a,b,u,c,apply_ik_correction=True,stabilize_leg_ik=True)
 def test_default_modifier_never_calls_new_leg_solver(self):
  from unittest.mock import patch
  u,b,a,c=fixture()
  with patch.object(p,'_apply_stable_leg_ik',side_effect=AssertionError('default changed')):p.modify_animation_with_world_compensation(a,b,u,c,apply_ik_correction=True)
 def test_additive_opt_in_matches_legacy_additive_bytes(self):
  u,b,a,c=fixture()
  for state in a.initial_bone_states:state.scale=[0.,0.,0.];state.position=[0.,0.,0.];state.rotation=Q[:]
  a.is_additive=True
  before=copy.deepcopy(a);after=copy.deepcopy(a)
  opts=dict(allow_additive=True,apply_offsets_to_additive=False,apply_ik_correction=True,preserve_unmodified_channels=True,preserve_source_key_times=True)
  p.modify_animation_with_world_compensation(before,b,u,c,**opts);r=p.modify_animation_with_world_compensation(after,b,u,c,stabilize_leg_ik=True,**opts);self.assertEqual(before.to_bytes(),after.to_bytes());self.assertEqual(r.leg_ik_evaluations,0)
 def test_opt_in_reports_leg_diagnostics(self):
  u,b,a,c=fixture();r=p.modify_animation_with_world_compensation(a,b,u,c,apply_ik_correction=True,stabilize_leg_ik=True);self.assertGreater(r.leg_ik_evaluations,0);self.assertGreaterEqual(r.leg_ik_max_target_displacement,0)
 def test_new_leg_state_is_not_shared_by_clips_threads_or_processes(self):
  u,b,a,c=fixture();raw=a.to_bytes();index=FakeResourceIndex({1:TocEntry(1,ANIMATION_TYPE_ID,bytearray(raw)),2:TocEntry(2,ANIMATION_TYPE_ID,bytearray(raw))},{})
  jobs=[BatchJob(i,'package',u,b,unit_context_signature(u,b)) for i in (1,2)]
  results=[build_batch_entries(index,jobs,c,apply_ik_correction=True,stabilize_leg_ik=True,threads=n,use_processes=process) for n,process in ((1,False),(2,False),(2,True))]
  for r in results:self.assertFalse(r.fatal_issues);self.assertEqual(len(r.animations),2);self.assertTrue(all(x.modification.leg_ik_evaluations>0 for x in r.animations));self.assertEqual(bytes(r.entries[0].toc_data),bytes(r.entries[1].toc_data))
  self.assertEqual([bytes(e.toc_data) for e in results[0].entries],[bytes(e.toc_data) for e in results[1].entries]);self.assertEqual([bytes(e.toc_data) for e in results[0].entries],[bytes(e.toc_data) for e in results[2].entries])

class SingleLegStartupTests(unittest.TestCase):
    @staticmethod
    def rotation(axis, degrees):
        half = math.radians(degrees) / 2
        return [v * math.sin(half) for v in axis] + [math.cos(half)]

    def fixture(self, angles, *, duration_frame=None):
        names = ['boss', 'l_thigh', 'l_knee', 'l_foot', 'r_thigh', 'r_knee', 'r_foot']
        bones = BonesData(names, list(range(1, 8)))
        transforms = [LocalTransform([0., 0., 0.], Q[:], [1., 1., 1.])]
        for y in (.15, -.15):
            transforms.extend([
                LocalTransform([0., y, 0.], Q[:], [1., 1., 1.]),
                LocalTransform([.4, 0., 0.], self.rotation([0., 0., 1.], 1.), [1., 1., 1.]),
                LocalTransform([.4, 0., 0.], Q[:], [1., 1., 1.]),
            ])
        unit = UnitData(0, 0, transforms, [None, 0, 1, 2, 0, 4, 5], bones.hashes[:])
        times = [i * 1000. / 30. for i in range(len(angles))]
        initial = [AnimationBoneState(t.position[:], t.rotation[:], t.scale[:]) for t in transforms]
        for knee, sign in ((2, 1), (5, -1)):
            initial[knee].rotation = self.rotation([0., 0., sign], angles[0])
        entries = [AnimationEntry(type=0, subtype=2, bone=0, time=23.5)]
        for time, flex in zip(times[1:], angles[1:]):
            for knee, sign in ((2, 1), (5, -1)):
                entries.append(AnimationEntry(type=0, subtype=5, bone=knee, time=time,
                                              data2=self.rotation([0., 0., sign], flex)))
        duration = times[duration_frame if duration_frame is not None else -1] / 1000.
        animation = AnimationData(initial_bone_states=initial, animation_length=duration, entries=entries)
        chains = {f'{side}_foot': p.IKChainConfig([f'{side}_thigh', f'{side}_knee'], 0.) for side in 'lr'}
        # A model with a longer lower leg: IK has real work to do even at frame zero.
        config = p.ModConfig({f'{side}_foot': [.04, 0., 0.] for side in 'lr'}, required_bone='boss',
                             ik_chains=chains, leg_ik_bind_axes=p.derive_leg_bind_axes(unit, bones, chains))
        return unit, bones, animation, config, times

    @staticmethod
    def run_clip(unit, bones, animation, config, **options):
        result = copy.deepcopy(animation)
        p.modify_animation_with_world_compensation(result, bones, unit, config,
            apply_ik_correction=True, stabilize_leg_ik=True, preserve_playback_timing=True, **options)
        return result

    @staticmethod
    def fk(unit, animation, times):
        positions, rotations, scales = p._build_tracks(animation)
        return [p._calculate_world_transforms([
            p.WorldTransform(positions[i].evaluate(t), rotations[i].evaluate(t), scales[i].evaluate(t))
            for i in range(len(unit.transforms))], unit.parents) for t in times]

    def check_against_aligned_bind(self, angles, *, compensated=False):
        unit, bones, source, config, times = self.fixture(angles)
        expected_config = copy.deepcopy(config)
        expected_config.leg_ik_bind_axes['r_foot'] = [0., 0., -1.]
        if compensated:
            # Turn the raw input plane over only in the effective pre-IK pose.
            config.leg_ik_bind_axes['r_foot'] = [0., 0., -1.]
            expected_config.leg_ik_bind_axes['r_foot'] = [0., 0., 1.]
            config.rotation_compensations['r_knee'] = [1., 0., 0., 0.]
            expected_config.rotation_compensations = copy.deepcopy(config.rotation_compensations)
        original_axes = copy.deepcopy(config.leg_ik_bind_axes)
        result = self.run_clip(unit, bones, source, config, apply_rotation_compensations=compensated)
        control = self.run_clip(unit, bones, source, expected_config, apply_rotation_compensations=compensated)
        self.assertEqual(config.leg_ik_bind_axes, original_axes)
        self.assertEqual(result.animation_length, source.animation_length)
        self.assertEqual([e for e in result.entries if e.subtype == 2], [source.entries[0]])
        self.assertEqual({e.time for e in result.entries if e.is_rotation}, set(times[1:]))
        output, aligned, original = (self.fk(unit, a, times) for a in (result, control, source))
        for frame, (out, good, src) in enumerate(zip(output, aligned, original)):
            for knee, foot in ((2, 3), (5, 6)):
                with self.subTest(frame=frame, knee=knee):
                    self.assertLess(math.dist(out[foot].position, src[foot].position), 1e-7)
                    self.assertLess(angle(out[foot].rotation, good[foot].rotation), 1e-4)
                    if not compensated:
                        self.assertLess(angle(out[foot].rotation, src[foot].rotation), 1e-4)
                    self.assertLess(math.dist(out[knee].position, good[knee].position), 1e-7)

    def test_ambiguous_start_uses_each_legs_first_reliable_bend(self):
        self.check_against_aligned_bind([1., 5., 10., 14., 18., 25., 34.])

    def test_startup_seed_uses_effective_rotation_not_raw_keys(self):
        self.check_against_aligned_bind([1., 5., 10., 14., 18., 25., 34.], compensated=True)

    def test_no_reliable_pose_in_playback_keeps_model_bind(self):
        for angles, duration_frame in (([1., 5., 8., 13.], None), ([1., 1., 35.], 1)):
            with self.subTest(angles=angles, duration_frame=duration_frame):
                u, b, a, c, times = self.fixture(angles, duration_frame=duration_frame)
                answer = self.run_clip(u, b, a, c)
                frame = self.fk(u, answer, times[:1])[0]
                self.assertLess(frame[5].position[1], frame[4].position[1] - .05)

    def test_bent_first_pose_does_not_use_model_bind(self):
        self.check_against_aligned_bind([25., 33., 40.])


    def test_leg_without_ik_correction_does_not_use_startup_scan(self):
        from unittest.mock import patch
        u, b, a, c, _ = self.fixture([1., 5., 20.])
        expected, actual = copy.deepcopy(a), copy.deepcopy(a)
        p.modify_animation_with_world_compensation(expected, b, u, c, preserve_playback_timing=True)
        with patch.object(p, '_find_leg_startup_axes', side_effect=AssertionError('IK disabled')):
            p.modify_animation_with_world_compensation(
                actual, b, u, c, preserve_playback_timing=True, stabilize_leg_ik=True)
        self.assertEqual(expected.to_bytes(), actual.to_bytes())

    def test_ambiguous_and_no_reliable_clip_do_not_share_startup_state(self):
        u, b, a, c, _ = self.fixture([1., 5., 10., 14., 18., 25., 34.])
        _, _, fallback, _, _ = self.fixture([1., 2., 9.])
        raw = {i: TocEntry(i, ANIMATION_TYPE_ID, bytearray(anim.to_bytes()))
               for i, anim in enumerate([a, fallback, a, fallback], start=1)}
        index = FakeResourceIndex(raw, {})
        jobs = [BatchJob(i, 'package', u, b, unit_context_signature(u, b)) for i in raw]
        revisions = []
        for threads, processes in ((1, False), (2, False), (2, True)):
            result = build_batch_entries(index, jobs, c, apply_ik_correction=True, stabilize_leg_ik=True,
                                         preserve_playback_timing=True, threads=threads, use_processes=processes)
            self.assertFalse(result.fatal_issues)
            self.assertEqual(len(result.entries), 4)
            entries = [bytes(entry.toc_data) for entry in result.entries]
            self.assertEqual(entries[:2], entries[2:])
            # The leading right knee bends on the clip side only when it has a
            # reliable pose of its own later in playback, even in mixed batches.
            fixed, unchanged = (self.fk(u, AnimationData.parse(entry), [0.])[0] for entry in entries[:2])
            self.assertGreater(fixed[5].position[1] - fixed[4].position[1], .05)
            self.assertLess(unchanged[5].position[1] - unchanged[4].position[1], -.05)
            revisions.append(entries)
        self.assertEqual(revisions, [revisions[0]] * 3)


if __name__=='__main__':unittest.main()

