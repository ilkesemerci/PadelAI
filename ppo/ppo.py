import torch
import torch.nn as nn


class PPO:
    def __init__(self, network,
                 lr: float = 3e-4,
                 clip_coef: float = 0.2,      # how far the policy may move per update (±20%)
                 update_epochs: int = 10,     # passes over the same rollout
                 minibatch_size: int = 64,
                 vf_coef: float = 0.5,        # weight of the critic loss
                 ent_coef: float = 0.0,       # weight of the exploration bonus
                 max_grad_norm: float = 0.5,  # gradient clipping
                 target_kl: float = None):    # optional early stop if the policy changes too much
        self.net = network
        self.clip_coef = clip_coef
        self.update_epochs = update_epochs
        self.minibatch_size = minibatch_size
        self.vf_coef = vf_coef
        self.ent_coef = ent_coef
        self.max_grad_norm = max_grad_norm
        self.target_kl = target_kl
        self.optimizer = torch.optim.Adam(network.parameters(), lr=lr, eps=1e-5)

    def update(self, buffer) -> dict:
        stats = {"pg_loss": [], "v_loss": [], "entropy": [], "approx_kl": [], "clipfrac": []}

        for epoch in range(self.update_epochs):
            for mb in buffer.get_minibatches(self.minibatch_size):
                # Re-evaluate the OLD actions with the CURRENT network
                _, new_log_prob, entropy, new_value = self.net.get_action_and_value(mb["obs"], mb["actions"])

                # 1) Ratio new/old (computed in log space for numerical stability)
                log_ratio = new_log_prob - mb["log_probs"]
                ratio = log_ratio.exp()

                # Diagnostics only: how much did the policy change?
                with torch.no_grad():
                    approx_kl = ((ratio - 1) - log_ratio).mean()
                    clipfrac = ((ratio - 1).abs() > self.clip_coef).float().mean()

                # 2) Normalize advantages within the minibatch
                adv = mb["advantages"]
                adv = (adv - adv.mean()) / (adv.std() + 1e-8)

                # 3) Clipped policy loss (negated, because we minimize)
                pg_loss_unclipped = -adv * ratio
                pg_loss_clipped = -adv * torch.clamp(ratio, 1 - self.clip_coef, 1 + self.clip_coef)
                pg_loss = torch.max(pg_loss_unclipped, pg_loss_clipped).mean()

                # 4) Critic loss: predict the actual returns
                v_loss = 0.5 * ((new_value - mb["returns"]) ** 2).mean()

                # 5) Entropy bonus: keep some randomness for exploration
                entropy_mean = entropy.mean()

                loss = pg_loss + self.vf_coef * v_loss - self.ent_coef * entropy_mean

                # 6) Gradient step with clipping
                self.optimizer.zero_grad()
                loss.backward()
                nn.utils.clip_grad_norm_(self.net.parameters(), self.max_grad_norm)
                self.optimizer.step()

                stats["pg_loss"].append(pg_loss.item())
                stats["v_loss"].append(v_loss.item())
                stats["entropy"].append(entropy_mean.item())
                stats["approx_kl"].append(approx_kl.item())
                stats["clipfrac"].append(clipfrac.item())

            # Optional: stop this update early if the policy already moved too far
            if self.target_kl is not None and approx_kl.item() > self.target_kl:
                break

        result = {k: sum(v) / len(v) for k, v in stats.items()}

        # How well does the critic explain the returns? 1 = perfect, 0 = no better than a constant
        y_pred = buffer.values.flatten()
        y_true = buffer.returns.flatten()
        var_y = y_true.var()
        result["explained_var"] = float("nan") if var_y == 0 else (1 - (y_true - y_pred).var() / var_y).item()
        return result


if __name__ == "__main__":
    # Mini sanity test: a one-step game where the best action[0] is exactly 0.5.
    # reward = -(action[0] - 0.5)^2   -> a working PPO must move the mean of action[0] toward 0.5.
    from network import ActorCritic
    from buffer import RolloutBuffer

    torch.manual_seed(0)
    net = ActorCritic(obs_dim=9, act_dim=3)
    ppo = PPO(net, lr=3e-3, update_epochs=4, minibatch_size=64)
    buf = RolloutBuffer(num_steps=64, num_agents=4, obs_dim=9, act_dim=3)
    test_obs = torch.randn(256, 9)

    def mean_a0():
        with torch.no_grad():
            return net.actor_mean(test_obs)[:, 0].mean().item()

    def std_a0():
        return net.actor_logstd.exp()[0].item()

    print(f"before   : mean action[0] = {mean_a0():+.3f}, std = {std_a0():.3f}")
    for it in range(40):
        buf.reset()
        for t in range(64):
            obs = torch.randn(4, 9)
            with torch.no_grad():
                action, log_prob, _, value = net.get_action_and_value(obs)
            reward = -(action[:, 0] - 0.5) ** 2
            buf.add(obs, action, log_prob, reward, torch.ones(4), value)   # done=1: one-step episodes
        buf.compute_advantages(last_value=torch.zeros(4))
        s = ppo.update(buf)
        if it % 10 == 0 or it == 39:
            print(f"iter {it:2d}  : mean action[0] = {mean_a0():+.3f}, std = {std_a0():.3f} | "
                  f"kl {s['approx_kl']:.4f} | clipfrac {s['clipfrac']:.2f} | expl_var {s['explained_var']:.2f}")
    print(f"after    : mean action[0] = {mean_a0():+.3f}   (target +0.500)")