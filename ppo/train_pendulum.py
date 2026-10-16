import sys
import time
import numpy as np
import torch
import gymnasium as gym

from network import ActorCritic
from buffer import RolloutBuffer
from ppo import PPO

# ---------------- settings ----------------
NUM_ENVS = 4              # 4 pendulums in parallel, like your 4 agents
NUM_STEPS = 256           # steps per env per rollout -> 1024 experiences per update
TOTAL_STEPS = 300_000
GAMMA = 0.9               # short horizon: pendulum rewards are immediate
GAE_LAMBDA = 0.95
LR = 1e-3
REWARD_SCALE = 0.1        # rewards go down to -16; scale them to a friendlier range
ACTION_SCALE = 2.0        # network outputs ~[-1, 1], pendulum torque is [-2, 2]
SEED = 1


def main():
    torch.manual_seed(SEED)
    np.random.seed(SEED)

    envs = [gym.make("Pendulum-v1") for _ in range(NUM_ENVS)]
    obs = np.stack([env.reset(seed=SEED + i)[0] for i, env in enumerate(envs)])
    obs_dim = envs[0].observation_space.shape[0]   # 3
    act_dim = envs[0].action_space.shape[0]        # 1

    net = ActorCritic(obs_dim, act_dim, hidden=64)
    ppo = PPO(net, lr=LR, update_epochs=10, minibatch_size=64)
    buf = RolloutBuffer(NUM_STEPS, NUM_ENVS, obs_dim, act_dim, gamma=GAMMA, gae_lambda=GAE_LAMBDA)

    ep_returns = np.zeros(NUM_ENVS)     # running (unscaled) return of the current episode, per env
    finished_returns = []               # returns of completed episodes, for logging
    num_iterations = TOTAL_STEPS // (NUM_STEPS * NUM_ENVS)
    start = time.time()

    for iteration in range(1, num_iterations + 1):
        # Linearly decay the learning rate to 0 over training
        frac = 1.0 - (iteration - 1) / num_iterations
        ppo.optimizer.param_groups[0]["lr"] = frac * LR

        # ---------- 1. PLAY: collect one rollout ----------
        buf.reset()
        for t in range(NUM_STEPS):
            obs_t = torch.as_tensor(obs, dtype=torch.float32)
            with torch.no_grad():
                action, log_prob, _, value = net.get_action_and_value(obs_t)

            # Clip only what we SEND to the env; the buffer keeps the unclipped action
            env_action = np.clip(action.numpy(), -1.0, 1.0) * ACTION_SCALE

            rewards = np.zeros(NUM_ENVS, dtype=np.float32)
            dones = np.zeros(NUM_ENVS, dtype=np.float32)
            next_obs = np.zeros_like(obs)

            for i, env in enumerate(envs):
                o, r, terminated, truncated, _ = env.step(env_action[i])
                ep_returns[i] += r
                r_scaled = r * REWARD_SCALE

                if truncated and not terminated:
                    # Time limit, not a real ending: add the critic's estimate of the cut-off future
                    with torch.no_grad():
                        v_final = net.get_value(torch.as_tensor(o, dtype=torch.float32)).item()
                    r_scaled += GAMMA * v_final

                if terminated or truncated:
                    dones[i] = 1.0
                    finished_returns.append(ep_returns[i])
                    ep_returns[i] = 0.0
                    o, _ = env.reset()

                rewards[i] = r_scaled
                next_obs[i] = o

            buf.add(obs_t, action, log_prob, rewards, dones, value)
            obs = next_obs

        # ---------- 2. EVALUATE: advantages ----------
        with torch.no_grad():
            last_value = net.get_value(torch.as_tensor(obs, dtype=torch.float32))
        buf.compute_advantages(last_value)

        # ---------- 3. IMPROVE: PPO update ----------
        s = ppo.update(buf)

        if iteration == 1 or iteration % 10 == 0:
            recent = np.mean(finished_returns[-20:]) if finished_returns else float("nan")
            steps = iteration * NUM_STEPS * NUM_ENVS
            print(f"steps {steps:7d} | avg return (last 20 ep) {recent:8.1f} | "
                  f"kl {s['approx_kl']:.4f} | clipfrac {s['clipfrac']:.2f} | "
                  f"expl_var {s['explained_var']:.2f} | std {net.actor_logstd.exp().mean().item():.3f} | "
                  f"{time.time() - start:5.0f}s")

    torch.save(net.state_dict(), "pendulum_ppo.pt")
    print("Saved pendulum_ppo.pt")

    if "--watch" in sys.argv:
        watch(net)


def watch(net, episodes=3):
    """Show the trained policy. Uses the MEAN action (no random noise)."""
    env = gym.make("Pendulum-v1", render_mode="human")
    for ep in range(episodes):
        obs, _ = env.reset()
        total, done = 0.0, False
        while not done:
            with torch.no_grad():
                mean = net.actor_mean(torch.as_tensor(obs, dtype=torch.float32))
            action = np.clip(mean.numpy(), -1.0, 1.0) * ACTION_SCALE
            obs, r, terminated, truncated, _ = env.step(action)
            total += r
            done = terminated or truncated
        print(f"watch episode {ep + 1}: return {total:.1f}")
    env.close()


if __name__ == "__main__":
    main()